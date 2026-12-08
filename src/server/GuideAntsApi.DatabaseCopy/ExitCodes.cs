namespace GuideAntsApi.DatabaseCopy;

public static class ExitCodes
{
    public const int Success = 0;
    public const int BadArguments = 1;

    /// <summary>A check refused the copy before anything was written anywhere.</summary>
    public const int Refused = 2;

    /// <summary>The copy started and failed; the Postgres transaction was rolled back.</summary>
    public const int Failed = 3;
}
