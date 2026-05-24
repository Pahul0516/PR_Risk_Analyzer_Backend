using System;
using System.Net.Http;
using System.Threading.Tasks;

namespace DemoApp.Services;

public class PaymentProcessor : IPaymentProcessor
{
    private readonly HttpClient _httpClient;
    private readonly PaymentConfig _config;

    public PaymentProcessor(HttpClient httpClient, PaymentConfig config)
    {
        _httpClient = httpClient;
        _config = config;
    }

    public async Task<PaymentResult> ChargeAsync(decimal amount, PaymentDetails payment)
    {
        if (amount <= 0)
            throw new ArgumentException("Charge amount must be positive.", nameof(amount));

        // Validate card details
        if (!IsValidCardNumber(payment.CardNumber))
            return PaymentResult.Declined("Invalid card number");

        if (payment.ExpiryDate < DateTime.UtcNow)
            return PaymentResult.Declined("Card has expired");

        var request = new ChargeRequest
        {
            Amount      = (long)(amount * 100), // convert to cents
            Currency    = "usd",
            CardToken   = await TokenizeCardAsync(payment),
            Description = "PrRiskAnalyzer demo charge",
            Metadata    = new() { ["customer"] = payment.CustomerId.ToString() }
        };

        var response = await SendToGatewayAsync("/v1/charges", request);
        return new PaymentResult
        {
            Success       = response.Status == "succeeded",
            TransactionId = response.Id,
            ErrorMessage  = response.FailureMessage
        };
    }

    public async Task<bool> RefundAsync(string transactionId)
    {
        if (string.IsNullOrWhiteSpace(transactionId))
            throw new ArgumentException("Transaction ID must not be empty.", nameof(transactionId));

        var response = await SendToGatewayAsync($"/v1/charges/{transactionId}/refunds", new { });
        return response.Status == "succeeded";
    }

    private async Task<string> TokenizeCardAsync(PaymentDetails payment)
    {
        // In production this would call the payment gateway tokenization endpoint
        // to avoid storing raw card data (PCI-DSS compliance)
        var tokenResponse = await SendToGatewayAsync("/v1/tokens", new
        {
            card = new
            {
                number   = payment.CardNumber,
                exp_month = payment.ExpiryDate.Month,
                exp_year  = payment.ExpiryDate.Year,
                cvc      = payment.Cvv
            }
        });
        return tokenResponse.Id;
    }

    private static bool IsValidCardNumber(string number)
    {
        // Luhn algorithm
        number = number.Replace(" ", "").Replace("-", "");
        if (number.Length < 13 || number.Length > 19) return false;

        int sum = 0;
        bool alternate = false;
        for (int i = number.Length - 1; i >= 0; i--)
        {
            if (!char.IsDigit(number[i])) return false;
            int digit = number[i] - '0';
            if (alternate)
            {
                digit *= 2;
                if (digit > 9) digit -= 9;
            }
            sum += digit;
            alternate = !alternate;
        }
        return sum % 10 == 0;
    }

    private async Task<GatewayResponse> SendToGatewayAsync(string path, object body)
    {
        // Simplified — real impl would serialize, set auth headers, handle retries
        await Task.Delay(10); // simulate network
        return new GatewayResponse { Id = Guid.NewGuid().ToString(), Status = "succeeded" };
    }

    private sealed record ChargeRequest
    {
        public long Amount { get; init; }
        public string Currency { get; init; } = "usd";
        public string? CardToken { get; init; }
        public string? Description { get; init; }
        public Dictionary<string, string> Metadata { get; init; } = [];
    }

    private sealed class GatewayResponse
    {
        public string Id { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? FailureMessage { get; set; }
    }
}
