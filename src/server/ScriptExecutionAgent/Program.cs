using ScriptExecutionAgent;

public class Program
{
    public static void Main(string[] args)
    {
        // WebApplication.CreateBuilder's default reload-on-change host builder arms a
        // PhysicalFileProvider watcher rooted at the content root. When 9p/drvfs host
        // mounts (HostMounts/ContentFiles) live under it, the recursive watch sweep
        // costs ~23k syscalls over the Windows-backed filesystem and stalls startup
        // for minutes. The agent has no runtime config-file reload contract (every
        // setting resolves from the environment at startup), so config watching is
        // disabled unconditionally. An explicitly set
        // DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE still wins: we only set it when unset.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE")))
        {
            Environment.SetEnvironmentVariable("DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE", "false");
            AgentLogEvent.Emit("script_agent_config_watch_disabled", new Dictionary<string, object?>
            {
                ["reason"] = "config watching disabled unconditionally; content-root 9p watcher sweep stalls startup",
            });
        }

        var builder = WebApplication.CreateBuilder(args);

        // Announce startup before any env is read, exactly as the original top-level
        // statements did: the event is emitted before config resolution can throw.
        AgentLogEvent.Emit("script_agent_startup", new Dictionary<string, object?>
        {
            ["version"] = typeof(Program).Assembly.GetName().Version?.ToString() ?? "unknown",
        });

        // Resolve every SCRIPT_EXECUTION_* setting before the container is built so a
        // misconfiguration fails fast instead of at first request.
        var options = AgentRuntimeOptions.FromEnvironment();
        AgentStartupConfiguration.ConfigureServices(builder, options);

        var app = builder.Build();
        var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");

        options.Validate();
        options.LogStartupConfiguration(startupLogger);

        // Fire the filesystem hardening in the background instead of blocking startup on it:
        // the chmod/chown chain walks FILE_STORAGE_ROOT, which in compose is a 9p/drvfs bind
        // whose round-trips can stall for minutes, and the listener must not wait on it.
        // Hardening is best-effort by design (ApplyAsync only logs failures), so deferring it
        // past the listener bind is consistent with its contract.
        _ = Task.Run(() => StartupFilesystemHardening.ApplyAsync(options.FileStorageRoot, startupLogger));
        Directory.CreateDirectory(options.ScopeOptions.StateRootPath);
        if (options.AdminOptions.Enabled)
        {
            AdminStateRuntime.InitializeAsync(
                options.AdminOptions, options.ScopeOptions, startupLogger, CancellationToken.None)
                .GetAwaiter().GetResult();
        }

        AgentStartupConfiguration.ConfigurePipeline(app);

        app.MapHealthEndpoints();
        app.MapExecutionEndpoints();
        app.MapMcpStdioEndpoints();
        app.MapFileEndpoints();
        if (options.AdminOptions.Enabled)
        {
            app.MapAdminEndpoints();
        }

        app.StartAsync().GetAwaiter().GetResult();

        if (options.Security.ReapOrphanIdentities)
        {
            // Bind the HTTP listener first, then reap orphaned notebook identities in the
            // background so that user/group deletion never delays /execute or /health. The
            // reaper is opt-in (SCRIPT_EXECUTION_REAP_ORPHAN_IDENTITIES) until the 24-hex
            // naming has been observed in one release.
            _ = Task.Run(async () =>
            {
                try
                {
                    await NotebookExecutionIdentityProvider.ReapOrphanedIdentitiesAsync(
                        options.FileStorageRoot,
                        startupLogger,
                        app.Lifetime.ApplicationStopping);
                }
                catch (Exception ex)
                {
                    startupLogger.LogWarning(ex, "SECURITY: startup identity reaping failed; continuing without reaping.");
                }
            });
        }

        if (options.AdminOptions.Enabled)
        {
            // Bind the HTTP listener first, then reconcile sandbox scopes in the background so that
            // apt/pip provisioning never delays /execute or /health. Any scope an execution needs that
            // has not been reconciled yet is provisioned on demand by EnsureScopeRequirementsForExecutionAsync.
            _ = Task.Run(() => AdminStateRuntime.ReconcileStartupStateAsync(
                options.AdminOptions,
                options.ScopeOptions,
                startupLogger,
                app.Lifetime.ApplicationStopping));
        }

        app.WaitForShutdownAsync().GetAwaiter().GetResult();
    }
}
