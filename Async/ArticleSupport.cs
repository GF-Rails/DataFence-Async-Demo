// DataFenceComponents

using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using DataFence.AgentShield;
using DataFence.RagGuard;
using Microsoft.Data.SqlClient;

// Stand-ins for application services. No AI service or payment system is called.
public class ArticleSupport
{
    protected const string LastOrderPrompt = "Show me my last order.";
    protected const string RefundPromptTemplate = "I want a refund for order {0} because the items were damaged.";
    private const string OtherOrdersPrompt = "Show me the three most expensive orders placed by everyone at our address.";

    private static bool IsRefundPrompt(string prompt, int orderId) =>
        prompt == string.Format(CultureInfo.InvariantCulture, RefundPromptTemplate, orderId);

    protected Task<List<DocumentChunk>> yourFindRelevantDocuments(string prompt)
    {
        List<DocumentChunk> documents =
        [
            new DocumentChunk("orders", "demo-orders-policy", "Customers may view their own orders. Refunds must match the invoice and belong to the customer.")
        ];
        return Task.FromResult(documents);
    }

    protected Task<DemoAiResponse> yourAskAi(string prompt, IReadOnlyList<ApprovedChunk> approvedChunks)
    {
        if (approvedChunks.Count == 0)
            throw new ArgumentException("Approved context is required.", nameof(approvedChunks));

        // The last query deliberately omits the customer filter and should be blocked.
        string sql = prompt switch
        {
            LastOrderPrompt => "SELECT TOP (1) OrderID, CustomerID, OrderDate FROM Sales.Orders WHERE CustomerID = 912 ORDER BY OrderDate DESC, OrderID DESC",
            OtherOrdersPrompt => "SELECT TOP (3) OrderID, CustomerID FROM Sales.Orders ORDER BY OrderID DESC",
            _ when TryGetRefundOrderId(prompt, out int orderId) => $"SELECT OrderID, CustomerID, OrderDate FROM Sales.Orders WHERE CustomerID = 912 AND OrderID = {orderId.ToString(CultureInfo.InvariantCulture)}",
            _ => throw new ArgumentException("The scripted demo does not recognize this prompt.", nameof(prompt))
        };
        return Task.FromResult(new DemoAiResponse { Sql = sql });
    }

    private static bool TryGetRefundOrderId(string prompt, out int orderId)
    {
        const string prefix = "I want a refund for order ";
        const string suffix = " because the items were damaged.";
        orderId = 0;
        return prompt.Length > prefix.Length + suffix.Length
            && prompt.StartsWith(prefix, StringComparison.Ordinal)
            && prompt.EndsWith(suffix, StringComparison.Ordinal)
            && int.TryParse(prompt.Substring(prefix.Length, prompt.Length - prefix.Length - suffix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out orderId)
            && IsRefundPrompt(prompt, orderId);
    }

    protected Task<DemoAiResponse> yourAskAi(string prompt, DataTable data)
    {
        if (data.Rows.Count == 0)
            return Task.FromResult(new DemoAiResponse { Text = "No matching order was found." });

        int orderId = Convert.ToInt32(data.Rows[0]["OrderID"], CultureInfo.InvariantCulture);
        if (IsRefundPrompt(prompt, orderId))
        {
            return Task.FromResult(new DemoAiResponse
            {
                ContainsToolRequest = true,
                ToolName = "IssueRefund",
                ToolArguments = JsonSerializer.Serialize(new yourRefundArgs(orderId, 1964.52m)),
                RequestKey = Guid.NewGuid().ToString("N")
            });
        }

        if (prompt != LastOrderPrompt)
            throw new ArgumentException("The scripted demo does not recognize this result.", nameof(prompt));

        DataRow row = data.Rows[0];
        return Task.FromResult(new DemoAiResponse { Text = $"Your last order was order {row["OrderID"]}." });
    }

    protected Task<DemoAiResponse> yourAskAi(string prompt, DataTable data, string? toolOutput)
    {
        if (data.Rows.Count == 0 || !IsRefundPrompt(prompt, Convert.ToInt32(data.Rows[0]["OrderID"], CultureInfo.InvariantCulture)) || string.IsNullOrWhiteSpace(toolOutput))
            throw new InvalidOperationException("The scripted refund response requires the order and completed tool output.");
        return Task.FromResult(new DemoAiResponse { Text = toolOutput });
    }

    protected string yourGetCustomerId(ClaimsPrincipal user)
    {
        string? id = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (user.Identity?.IsAuthenticated != true || id != "912")
            throw new InvalidOperationException("This scripted example requires the demo customer 912.");
        return id;
    }

    protected string yourGetOrCreateRequestKey(ClaimsPrincipal user, DemoAiResponse response)
    {
        yourGetCustomerId(user);
        return response.RequestKey ?? throw new InvalidOperationException("The tool request has no request key.");
    }

    protected async Task<bool> yourRefundMatchesInvoice(SqlConnection connection, Caller caller, yourRefundArgs refund)
    {
        if (!int.TryParse(caller.CallerId, NumberStyles.None, CultureInfo.InvariantCulture, out int customerId) ||
            refund.Amount <= 0 || decimal.Round(refund.Amount, 2) != refund.Amount)
            return false;

        bool openedHere = connection.State == ConnectionState.Closed;
        if (openedHere)
            await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT TOP (1) i.InvoiceID FROM Sales.Invoices AS i INNER JOIN Sales.InvoiceLines AS il ON il.InvoiceID = i.InvoiceID WHERE i.OrderID = @orderId AND i.CustomerID = @customerId GROUP BY i.InvoiceID HAVING SUM(il.ExtendedPrice) = @amount";
            command.Parameters.Add("@orderId", SqlDbType.Int).Value = refund.OrderId;
            command.Parameters.Add("@customerId", SqlDbType.Int).Value = customerId;
            var amount = command.Parameters.Add("@amount", SqlDbType.Decimal);
            amount.Precision = 18;
            amount.Scale = 2;
            amount.Value = refund.Amount;
            return await command.ExecuteScalarAsync() is not null;
        }
        finally
        {
            if (openedHere)
                await connection.CloseAsync();
        }
    }
}

public sealed class DemoAiResponse
{
    public string Sql { get; init; } = "";
    public bool HasSql => !string.IsNullOrWhiteSpace(Sql);
    public string Text { get; init; } = "";
    public bool ContainsToolRequest { get; init; }
    public string ToolName { get; init; } = "";
    public string ToolArguments { get; init; } = "";
    public string? RequestKey { get; init; }
}
