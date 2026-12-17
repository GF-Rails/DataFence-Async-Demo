# Async article example

## Setup and run

1. Ensure nuget.org is enabled as a NuGet package source. The project restores DataFence packages at version 1.1.7 and does not require local DataFence DLLs.
2. Download Microsoft's [WideWorldImporters sample database](https://go.microsoft.com/fwlink/?LinkId=2384724) and restore the backup appropriate for your SQL Server edition. Update the connection string in `ArticleDemo.cs`.
3. Open `Async.sln` in Visual Studio with the .NET desktop development workload installed, then build and run. The project targets .NET 8 and restores its dependencies from the configured NuGet sources.

The audit logs will be in the root folder.

Press Enter to close the console when the demo finishes.

## About the example

The document search and AI responses are scripted. The demo queries customer 912's latest order, simulates a refund for order 73344, and attempts a query Guardrails should block. The refund requires an invoice total of 1964.52; modified sample data may produce different results or deny it. No payment is made.

This is illustrative code, not a production authorization or payment system. Production applications need real authentication, row-level authorization, durable approval and request state, and protected audit logs.
