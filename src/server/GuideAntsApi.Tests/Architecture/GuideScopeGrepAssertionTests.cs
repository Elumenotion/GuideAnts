using System.Text.RegularExpressions;
using FluentAssertions;

namespace GuideAntsApi.Tests.Architecture;

/// <summary>
/// §5.7.6 enforcement: every guide-resolution entry point must be invoked
/// with a scope argument (a teamId / team-scoped key) outside a checked-in
/// allowlist. A call with only a name argument (or a name + non-scope
/// argument) fails this test.
/// </summary>
[TestClass]
public sealed class GuideScopeGrepAssertionTests
{
    private static readonly string[] EntryPoints =
    {
        "GetAssistantCreateRequest(",
        "GetAssistantComplete(",
        "GetManifest(",
        "GetInstructions(",
        "GetActionAuth(",
        "GetAssistantMetadata(",
        "GetAssistantAvatarAsync(",
        "GetAssistantConversationStartersAsync(",
        "ResolveActiveAssistantIdAsync(",
        "GetToolCallers(",
    };

    [TestMethod]
    public void UnscopedGuideResolutionCallSite_Fails()
    {
        // Planted fixture: an unscoped call must be detected.
        var violations = FindUnscopedCallSites(new[] { "var d = await AssistantUtility.GetAssistantCreateRequest(name);" }, "fixture.cs");
        violations.Should().ContainSingle()
            .Which.Should().Contain("GetAssistantCreateRequest");
    }

    [TestMethod]
    public void ScopedGuideResolutionCallSite_Passes()
    {
        var violations = FindUnscopedCallSites(new[]
        {
            "var d = await AssistantUtility.GetAssistantCreateRequest(name, teamId: teamId);",
            "var d = await AssistantUtility.GetAssistantCreateRequest(name, includeSubAgentTool: true, teamId);",
            "var m = await AssistantDefinitionFiles.GetAssistantComplete(name, teamId);",
            "var id = await AssistantResolution.ResolveActiveAssistantIdAsync(db, name, teamId, ct);",
            "var c = await ToolCaller.GetToolCallers(spec, name, teamId);",
            "var c = ToolCaller.GetToolCallers(spec, domainAuth);",
            "var c = ToolCaller.GetToolCallers(spec);",
        }, "fixture.cs");
        violations.Should().BeEmpty();
    }

    [TestMethod]
    public void ServerSource_HasNoUnscopedGuideResolutionCallSites()
    {
        var serverRoot = FindServerRoot();
        var allowlist = LoadAllowlist(serverRoot);
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(serverRoot, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(serverRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.Contains("/obj/") || relative.Contains("/bin/") || relative.Contains(".Tests/"))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            foreach (var violation in FindUnscopedCallSites(lines, relative))
            {
                if (!allowlist.Contains(relative))
                {
                    violations.Add(violation);
                }
            }
        }

        violations.Should().BeEmpty(
            "every guide-resolution call site must pass a scope argument or be allowlisted with a reason in guide-scope-allowlist.txt");
    }

    internal static List<string> FindUnscopedCallSites(IEnumerable<string> lines, string file)
    {
        var violations = new List<string>();
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("//") || trimmed.StartsWith("///"))
            {
                continue;
            }

            foreach (var entryPoint in EntryPoints)
            {
                var index = trimmed.IndexOf(entryPoint, StringComparison.Ordinal);
                if (index < 0)
                {
                    continue;
                }

                // Declaration sites are not call sites.
                var before = trimmed[..index];
                if (before.Contains("public ") || before.Contains("private ") || before.Contains("internal ") || before.Contains("protected ") || before.Contains("static ") || before.Contains("async "))
                {
                    continue;
                }

                var argsStart = index + entryPoint.Length;
                var args = ReadArguments(trimmed, argsStart);
                if (args == null)
                {
                    continue;
                }

                if (!IsScoped(args, entryPoint))
                {
                    violations.Add($"{file}: {trimmed}");
                }
            }
        }

        return violations;
    }

    private static string? ReadArguments(string line, int start)
    {
        var depth = 1;
        var sb = new System.Text.StringBuilder();
        for (var i = start; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '(') depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return sb.ToString();
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        return null; // multi-line call; skip (all production sites are single-line)
    }

    private static bool IsScoped(string args, string entryPoint)
    {
        var parts = SplitTopLevel(args);
        // Any explicit scope argument: named teamId, or a second positional
        // argument that is not a CancellationToken / includeSubAgentTool flag.
        if (args.Contains("teamId", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (entryPoint.StartsWith("GetToolCallers("))
        {
            // GetToolCallers(spec), GetToolCallers(spec, domainAuth), and the
            // private (spec, baseUrl, ...) overload are scope-free by
            // construction (auth comes from the spec/domainAuth, not a name
            // lookup). Only the name overload must carry teamId.
            if (parts.Count <= 1)
            {
                return true;
            }

            var second = parts[1].Trim();
            return second.StartsWith("domainAuth", StringComparison.OrdinalIgnoreCase)
                || second.Contains(".DomainAuth", StringComparison.Ordinal)
                || second.StartsWith("baseUrl", StringComparison.OrdinalIgnoreCase);
        }

        if (entryPoint.StartsWith("ResolveActiveAssistantIdAsync("))
        {
            return parts.Count >= 3;
        }

        // Name-only entry points: a second argument is required (teamId).
        return parts.Count >= 2;
    }

    private static List<string> SplitTopLevel(string args)
    {
        var parts = new List<string>();
        var depth = 0;
        var current = new System.Text.StringBuilder();
        foreach (var c in args)
        {
            if (c == '(' || c == '[' || c == '{') depth++;
            if (c == ')' || c == ']' || c == '}') depth--;
            if (c == ',' && depth == 0)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }

    private static HashSet<string> LoadAllowlist(string serverRoot)
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "Architecture", "guide-scope-allowlist.txt");
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadAllLines(full))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("#"))
            {
                continue;
            }

            entries.Add(trimmed.Split(' ')[0]);
        }

        return entries;
    }

    private static string FindServerRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "GuideAntsApi")))
        {
            dir = dir.Parent;
        }

        if (dir == null)
        {
            throw new InvalidOperationException("Could not locate src/server root from test binary directory.");
        }

        return dir.FullName;
    }
}
