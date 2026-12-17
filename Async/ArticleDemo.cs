// DataFenceComponents

using System;
using System.Security.Claims;
using System.Threading.Tasks;
using DataFence.RagGuard;
using DataFence.Guardrails;
using DataFence.AgentShield;
using DataFence.OutputGuard;

public class ArticleDemo : ArticleSupport
{
    private DataFence.RagGuard.RagGuard ragGuard = null!;
    private DataFenceGuardrails guardrails = null!;
    private DataFence.AgentShield.AgentShield agentShield = null!;
    private DataFence.OutputGuard.OutputGuard outputGuard = null!;
    private Microsoft.Data.SqlClient.SqlConnection connection = null!;

    // Your application passes the signed-in user to Run.
    public async Task Run(ClaimsPrincipal user)
    {
        Setup();
        await using var connectionToDispose = connection;

        string[] prompts =
        {
            "Show me my last order.",
            "I want a refund for order 73344 because the items were damaged.",
            "Show me the three most expensive orders placed by everyone at our address."
        };

        foreach (string prompt in prompts)
        {
            if (prompt != "Show me my last order.")
                Console.WriteLine();
            Console.WriteLine(prompt);

            // Guardrails checks the prompt before it goes to the AI.
            // You can also hook a Classifier to Guardrails to block prompts that are not relevant to your application.
            var promptCheck = await guardrails.ValidateAsync(
                new DataFenceInput { Prompt = prompt, User = user });
            if (!promptCheck.Approved) { Console.WriteLine("Assistant: I can't process that request."); continue; }

            // Your method finds document chunks; RagGuard checks them.
            var documents = await yourFindRelevantDocuments(prompt);
            var documentScan = await ragGuard.EvaluateAsync(documents, user);
            if (documentScan.ApprovedChunks.Count == 0) { Console.WriteLine("Assistant: I couldn't find any usable context."); continue; }

            // Send the prompt and approved chunks to the AI to get SQL.
            var aiResponse = await yourAskAi(prompt, documentScan.ApprovedChunks);

            // Guardrails checks and runs the SQL for this customer.
            if (!aiResponse.HasSql)
            { Console.WriteLine("Assistant: I couldn't retrieve the information."); continue; }

            var input = new DataFenceInput
            {
                Sql = aiResponse.Sql,
                RequiredColumnValue = yourGetCustomerId(user),
                User = user
            };
            var query = await guardrails.ValidateAsync(input);
            if (!query.Approved) { Console.WriteLine("Assistant: I can't process that request."); continue; }
            query = await guardrails.SubmitAsync(query);
            if (!query.Approved || query.Data == null) { Console.WriteLine("Assistant: I couldn't retrieve the information."); continue; }

            // Give the query results to the AI. It may request a tool.
            aiResponse = await yourAskAi(prompt, query.Data);

            if (aiResponse.ContainsToolRequest)
            {
                // Your application creates a key and reuses it for retries.
                string requestKey = yourGetOrCreateRequestKey(user, aiResponse);

                // AgentShield checks the requested tool.
                var result = await agentShield.RunAsync(
                    user, aiResponse.ToolName, aiResponse.ToolArguments, requestKey);

                if (result.Status != AgentShieldStatus.Completed)
                    { Console.WriteLine("Assistant: The request could not be completed. Tool status: " + result.Status + ", approval: " + result.ApprovalId); continue; }

                // Give the AI the actual tool result for its final response.
                aiResponse = await yourAskAi(prompt, query.Data, result.ReplayableOutput);
            }

            // OutputGuard checks the final response for this user.
            var answer = await outputGuard.EvaluateAsync(aiResponse.Text, user);
            if (answer.IsAllowed) Console.WriteLine("Assistant: " + answer.SanitizedText);
            else Console.WriteLine("Assistant: I'm sorry, I can't provide that response.");
        }
    }

    private void Setup()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Async.sln")))
            folder = folder.Parent;
        var logFolder = folder?.FullName
            ?? throw new DirectoryNotFoundException("Could not find Async.sln in the application folder or its parent folders.");

        var ragLog   = new DataFence.RagGuard.AuditLog(Path.Combine(logFolder, "rag.log"), tamperEvident: true);
        var guardLog = new DataFence.Guardrails.AuditLog(Path.Combine(logFolder, "guard.log"), tamperEvident: true);
        var agentLog = new DataFence.AgentShield.AuditLog(Path.Combine(logFolder, "agent.log"), tamperEvident: true);
        var outputLog = new DataFence.OutputGuard.AuditLog(Path.Combine(logFolder, "output.log"), tamperEvident: true);

        ragGuard = new DataFence.RagGuard.RagGuard(new RagGuardOptions(), ragLog);

        string connectionString = "Server=localhost;Database=WideWorldImporters;User Id=sa;Password=;TrustServerCertificate=True;";
        connection = new Microsoft.Data.SqlClient.SqlConnection(connectionString);

        var guardOptions = new DataFenceGuardrailsOptions();
        guardOptions.AuditLogger.AuditLog = guardLog;
        guardOptions.DatabaseGuardrails.Connection = connection;
        guardOptions.SqlGuardrails.RequiredColumn = "CustomerID";
        guardOptions.SqlGuardrails.AllowedTables.Add("Sales.Orders");
        guardOptions.SqlGuardrails.AllowedTables.Add("Sales.Invoices");
        guardrails = new DataFenceGuardrails(guardOptions);

        var agentOptions = new AgentShieldOptions();
        agentOptions.AuditLog = agentLog;
        agentOptions.ApproverGroup = "Managers";
        agentShield = new DataFence.AgentShield.AgentShield(agentOptions);
        var tool = agentShield.Tool<yourRefundArgs>("IssueRefund", yourIssueRefund);

        // Your application's rule checks that the refund matches the invoice.
        tool.RuleAsync("MatchInvoice", yourCheckRefund);

        // This demo's rule requires approval for refunds over $2,000.
        tool.If("Amount > 2000", Rules.NeedsApproval);

        var outputOptions = new OutputGuardOptions { AuditLog = outputLog };
        outputGuard = new DataFence.OutputGuard.OutputGuard(outputOptions);
    }

    // Your code, not a DataFence method: check ownership and the invoice amount.
    public async Task<RuleOutcome> yourCheckRefund(Caller caller, yourRefundArgs refund)
    {
        if (await yourRefundMatchesInvoice(connection, caller, refund))
            return Rules.Pass;

        return Rules.Deny();
    }

    // Your application's refund method.
    public Task<string> yourIssueRefund(yourRefundArgs refund)
    {
        return Task.FromResult($"Your refund for order {refund.OrderId} has been processed.");
    }
}

public record yourRefundArgs(int OrderId, decimal Amount);
