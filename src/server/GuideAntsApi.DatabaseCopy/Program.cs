namespace GuideAntsApi.DatabaseCopy;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true; // let the copy roll back instead of dying mid-transaction
            cancellation.Cancel();
        };

        return await CopyCommand.RunAsync(args, Console.Out, CopyHooks.None, cancellation.Token);
    }
}
