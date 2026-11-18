using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using NetAI.ResxTranslator.Core.Config;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace NetAI.ResxTranslator.Core;

/// <summary>
///     Minimaler Client für OpenAI-kompatible Endpoints (<c>POST {baseUrl}v1/chat/completions</c>).
///     Alle Verbindungsparameter kommen aus <see cref="LlmConnectionSettings" /> (aiConfiguration).
/// </summary>
public class LocalLlmClient
{
    private readonly HttpClient _http;
    private readonly LlmConnectionSettings _settings;
    private readonly Uri _endpoint;
    private readonly string? _apiKey;

    /// <param name="settings">Verbindungseinstellungen; <c>null</c> = Defaults (http://localhost:8081/).</param>
    /// <param name="httpClient">Optionaler, extern verwalteter HttpClient (BaseAddress/Timeout werden nicht verändert).</param>
    public LocalLlmClient(LlmConnectionSettings? settings = null, HttpClient? httpClient = null)
    {
        _settings = settings ?? new LlmConnectionSettings();
        _settings.Normalize();
        _settings.Validate();

        // Timeout wird pro Request über ein CancellationToken umgesetzt, damit auch ein
        // von außen übergebener HttpClient die konfigurierten timeoutMinutes respektiert.
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _endpoint = new Uri(new Uri(_settings.BaseUrl, UriKind.Absolute), "v1/chat/completions");
        _apiKey = _settings.ResolveApiKey();
    }

    public LlmConnectionSettings Settings => _settings;

    public async Task<string> AskAsync(string userMessage, string? systemMessage = null, CancellationToken ct = default)
    {
        var messages = new List<object>();
        if (systemMessage is not null)
        {
            messages.Add(new { role = "system", content = systemMessage });
        }

        messages.Add(new { role = "user", content = userMessage });

        var jsonPayload = JsonConvert.SerializeObject(new
        {
            model = _settings.Model,
            temperature = _settings.Temperature,
            messages,
            stream = false
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
        };

        if (_apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(_settings.TimeoutMinutes));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LlmUnavailableException(
                $"LLM request to '{_endpoint}' timed out after {_settings.TimeoutMinutes} minute(s) (aiConfiguration.timeoutMinutes).");
        }
        catch (HttpRequestException ex)
        {
            // Transportfehler (Verbindung abgelehnt, DNS, TLS, …) – HTTP-Statusfehler werden unten separat behandelt
            throw new LlmUnavailableException($"LLM endpoint '{_endpoint}' is not reachable: {ex.GetBaseException().Message}", ex);
        }

        using (response)
        {
#if NET6_0_OR_GREATER
            var responseString = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
#else
            var responseString = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
#endif
            if (!response.IsSuccessStatusCode)
            {
                var body = responseString.Length > 500 ? responseString.Substring(0, 500) + "…" : responseString;
                throw new HttpRequestException(
                    $"LLM endpoint '{_endpoint}' returned {(int)response.StatusCode} {response.ReasonPhrase}: {body}");
            }

            // SelectToken liefert null statt einer Exception, wenn "choices" fehlt oder leer ist
            return JObject.Parse(responseString).SelectToken("choices[0].message.content")?.ToString() ?? string.Empty;
        }
    }
}
