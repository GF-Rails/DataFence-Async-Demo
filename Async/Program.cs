// DataFenceComponents

using DataFence.AgentShield;

try
{
    var user = DataFenceUser.Create("912");
    await new ArticleDemo().Run(user);

    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("The demo could not complete:");
    Console.Error.WriteLine(ex);
    return 1;
}
finally
{
    if (!Console.IsInputRedirected)
        Console.ReadLine();
}
