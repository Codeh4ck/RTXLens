using System.Diagnostics;
using System.Security.Cryptography;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Security;
using RTXLens.Plugins.Msi.Contracts.Safeguard;

namespace RTXLens.Service.Fleet;

internal sealed partial class WorkstationActions
{
    public ApprovedSafeguard[] Safeguards()
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(SafeguardStorage.DefaultRoot))
        {
            return [];
        }

        var saved = new List<ApprovedSafeguard>();
        try
        {
            var store = new SafeguardStorage();
            foreach (var id in store.Ids(SafeguardArea.Bindings))
            {
                try
                {
                    if (store.Read<SafeguardBinding>(SafeguardArea.Bindings, id) is { } binding && binding.Id == id)
                    {
                        binding.Validate();

                        var script = SafeguardScripts.Get(binding.ScriptId);
                        saved.Add(new(id, script.Name, binding.Connector, binding.DelayMs, script.IsSimulation));
                    }
                }
                catch (Exception error)
                {
                    logger.LogDebug(error, "Skipping unavailable Safeguard+ action {Id}", id);
                }
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Cannot read local Safeguard+ actions");
        }

        return [.. saved.OrderBy(item => item.Connector).ThenBy(item => item.Id)];
    }

    private static WorkstationResult RunSafeguard(FleetPeer manager, WorkstationCommand command, CancellationToken token)
    {
        var id = command.Id;

        if (!OperatingSystem.IsWindows()
            || !Guid.TryParseExact(command.Target, "N", out var selected)
            || !manager.ApprovedBindings.Contains(selected)
            || new SafeguardStorage().Read<SafeguardBinding>(SafeguardArea.Bindings, selected) is not { } binding
            || binding.Id != selected)
        {
            return new(id, CommandOutcome.Rejected, "This action is unavailable or no longer approved.");
        }

        binding.Validate();

        var script = SafeguardScripts.Get(binding.ScriptId);
        if (!script.IsSimulation && !manager.Permissions.HasFlag(FleetPermissions.Shutdown | FleetPermissions.LimitPower))
        {
            return new(id, CommandOutcome.Rejected, "This action requires shutdown and power limit permissions.");
        }

        var directory = Path.Combine(AppContext.BaseDirectory, "SafeguardScripts");
        var entry = Path.Combine(directory, script.FileName);

        if (!Matches(entry, binding.ScriptHash)
            || !Matches(Path.Combine(directory, "SafeguardWorkflow.ps1"), binding.WorkflowHash)
            || !Matches(binding.AfterburnerPath, binding.ExecutableHash))
        {
            return new(id, CommandOutcome.Rejected, "The installed files changed. Configure Safeguard+ again on the Agent.");
        }

        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = directory,
            ArgumentList =
            {
                "-NoLogo",
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "RemoteSigned",
                "-File",
                entry,
                "-BindingId",
                binding.Id.ToString("D")
            }
        };

        token.ThrowIfCancellationRequested();

        using var process = Process.Start(start);

        return process is null
            ? new(id, CommandOutcome.Rejected, "Safeguard+ failed to start.")
            : new(id, CommandOutcome.Requested, "Workflow launched. Check Safeguard+ history on the Agent for the outcome.");

        static bool Matches(string path, string expected)
        {
            ProtectedInstallationFile.Require(path);

            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}
