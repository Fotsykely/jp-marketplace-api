using System.Security.Cryptography;
using System.Text;

namespace JP.Api.IntegrationTests.Infrastructure;

/// <summary>Builds and signs Stripe webhook calls exactly like Stripe does, so tests can exercise the real endpoint.</summary>
public static class StripeTestEvents
{
    public static string EventJson(string eventId, string type, string sessionId, string paymentStatus, string paymentIntentId) => $$"""
        {
          "id": "{{eventId}}",
          "object": "event",
          "type": "{{type}}",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "data": {
            "object": {
              "id": "{{sessionId}}",
              "object": "checkout.session",
              "payment_status": "{{paymentStatus}}",
              "payment_intent": "{{paymentIntentId}}"
            }
          }
        }
        """;

    /// <summary>Stripe's scheme: header "t=timestamp,v1=HMAC-SHA256(secret, "timestamp.payload")".</summary>
    public static string Sign(string payload, string secret = JpWebApplicationFactory.StripeWebhookSecret)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{payload}"));
        return $"t={timestamp},v1={Convert.ToHexStringLower(hash)}";
    }

    public static Task<HttpResponseMessage> PostWebhookAsync(HttpClient client, string payload, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripe/webhook")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        if (signature is not null) request.Headers.Add("Stripe-Signature", signature);
        return client.SendAsync(request);
    }
}
