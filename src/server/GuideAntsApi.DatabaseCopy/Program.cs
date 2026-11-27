namespace GuideAntsApi.DatabaseCopy;

internal static class Program
{
    public static Task<int> Main(string[] args)
    {
        var parsed = CopyArgumentsParser.Parse(args);
        if (parsed.HelpRequested)
        {
            Console.WriteLine(CopyArgumentsParser.Usage);
            return Task.FromResult(ExitCodes.Success);
        }

        if (parsed.Error is not null)
        {
            Console.Error.WriteLine(parsed.Error);
            Console.Error.WriteLine();
            Console.Error.WriteLine(CopyArgumentsParser.Usage);
            return Task.FromResult(ExitCodes.BadArguments);
        }

        // Interim: Task 8 replaces this with CopyCommand.RunAsync.
        Console.WriteLine("Arguments accepted; the copy itself arrives in Task 8.");
        return Task.FromResult(ExitCodes.Refused);
    }
}
