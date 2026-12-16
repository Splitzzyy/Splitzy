using Google.Apis.Auth.OAuth2;
using splitzy_dotnet.Extensions;
using System.Net.Http.Headers;
using System.Text.Json;

namespace splitzy_dotnet.Services.Push
{
    public enum PushResult
    {
        Sent,

        /// <summary>The token is no longer valid (app uninstalled, or the token belongs to another project).</summary>
        Unregistered,

        /// <summary>A temporary failure: try again later.</summary>
        Retry,

        /// <summary>Rejected for good: trying again would not help.</summary>
        Failed
    }

    public interface IFcmSender
    {
        Task<PushResult> SendAsync(string token, IReadOnlyDictionary<string, string> data, CancellationToken cancellationToken);
    }

    public interface IFcmAccessTokenSource
    {
        Task<string> GetAccessTokenAsync(CancellationToken cancellationToken);
    }

    /// <summary>OAuth access tokens of the Firebase service account; the credential caches and refreshes them.</summary>
    public sealed class GoogleFcmAccessTokenSource(ISplitzyConfig config) : IFcmAccessTokenSource
    {
        private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";

        private readonly Lazy<GoogleCredential> _credential = new(() =>
            CredentialFactory.FromFile<ServiceAccountCredential>(config.Push.CredentialsFile)
                .ToGoogleCredential()
                .CreateScoped(Scope));

        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) =>
            _credential.Value.UnderlyingCredential.GetAccessTokenForRequestAsync(cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Sends one data message through the FCM HTTP v1 API. Data only (no "notification" block), so the app builds the
    /// notification itself; high priority, so it is delivered while the phone is idle.
    /// </summary>
    public sealed class FcmSender(HttpClient http, ISplitzyConfig config, IFcmAccessTokenSource tokens, ILogger<FcmSender> logger)
        : IFcmSender
    {
        /// <summary>A notification older than this is not worth showing any more.</summary>
        public const string TimeToLive = "86400s";

        public async Task<PushResult> SendAsync(string token, IReadOnlyDictionary<string, string> data, CancellationToken cancellationToken)
        {
            var url = $"https://fcm.googleapis.com/v1/projects/{Uri.EscapeDataString(config.Push.ProjectId)}/messages:send";
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new
                {
                    message = new
                    {
                        token,
                        data,
                        android = new { priority = "HIGH", ttl = TimeToLive }
                    }
                })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAccessTokenAsync(cancellationToken));

            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                logger.LogWarning(ex, "FCM could not be reached");
                return PushResult.Retry;
            }

            using (response)
            {
                if (response.IsSuccessStatusCode)
                    return PushResult.Sent;

                var status = (int)response.StatusCode;
                var errorCode = await ReadErrorCodeAsync(response, cancellationToken);

                if (errorCode is "UNREGISTERED" or "SENDER_ID_MISMATCH")
                    return PushResult.Unregistered;

                // 401: the access token expired on the way; the credential fetches a new one next time
                if (status is 401 or 429 || status >= 500)
                    return PushResult.Retry;

                logger.LogWarning("FCM rejected a message. Status={Status} ErrorCode={ErrorCode}", status, errorCode);
                return PushResult.Failed;
            }
        }

        /// <summary>The FCM error code in <c>error.details[].errorCode</c>, if the body has one.</summary>
        private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            try
            {
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (document.RootElement.TryGetProperty("error", out var error)
                    && error.TryGetProperty("details", out var details)
                    && details.ValueKind == JsonValueKind.Array)
                {
                    foreach (var detail in details.EnumerateArray())
                    {
                        if (detail.TryGetProperty("errorCode", out var code) && code.ValueKind == JsonValueKind.String)
                            return code.GetString();
                    }
                }
            }
            catch (JsonException)
            {
            }

            return null;
        }
    }
}
