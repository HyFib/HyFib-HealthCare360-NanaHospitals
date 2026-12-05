using System.Globalization;

namespace HyFib.HealthCare360.LabAgent;

/// <summary>
/// The backup witness's commands (SRS BKS-04), run as an administrator:
/// <list type="bullet">
/// <item><c>HC360LabAgent.exe witness --synced-folder "C:\Users\lab\OneDrive - Nana Hospitals\HC360-Backups" --vault D:\HC360-Vault
/// [--quota-gb 120] [--database-only] [--every-minutes 60] [--config &lt;agent.json&gt;]</c>, which Install-HC360LabAgent.ps1
/// runs: checks the settings and saves them in backup-witness.json beside agent.json, for the service's next pass, and says
/// what it found of the synced folder. They are saved before OneDrive has brought the folder here too.</item>
/// <item><c>HC360LabAgent.exe witness --off</c>: the witness stops; the vault is left as it is.</item>
/// <item><c>HC360LabAgent.exe vault-restore --to D:\HC360-Restore [--backup &lt;id&gt;|latest] [--vault D:\HC360-Vault]</c>:
/// writes a backup the vault holds out to an empty folder, laid out as the synced folder and each file checked, for
/// Restore-HC360.ps1 on the server or the restore drill on another machine (DEPLOYMENT.md section 8).</item>
/// </list>
/// </summary>
internal static class WitnessCommand
{
    private static readonly HashSet<string> SwitchNames = new(["off", "database-only"], StringComparer.OrdinalIgnoreCase);

    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, IWitnessFiles files)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(files);
        var (options, switches) = Parse(args);
        var path = AgentPaths.WitnessFileBeside(options.GetValueOrDefault("config") ?? AgentConfiguration.DefaultPath);
        if (switches.Contains("off"))
        {
            File.Delete(path);
            output.WriteLine("The backup witness is off: this PC no longer checks or keeps the backups. The vault is left as it is.");
            return 0;
        }

        var settings = new BackupWitnessSettings
        {
            SyncedFolder = options.GetValueOrDefault("synced-folder"),
            VaultDirectory = options.GetValueOrDefault("vault"),
            DatabaseOnly = switches.Contains("database-only"),
        };
        if (options.TryGetValue("quota-gb", out var quota))
        {
            if (!int.TryParse(quota, NumberStyles.None, CultureInfo.InvariantCulture, out var gb))
            {
                return Fail(error, "Give the vault's quota in whole GB with --quota-gb, for example 120.");
            }

            settings.VaultQuotaGb = gb;
        }

        if (options.TryGetValue("every-minutes", out var every))
        {
            if (!int.TryParse(every, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
            {
                return Fail(error, "Give how often the witness looks in whole minutes with --every-minutes, for example 60.");
            }

            settings.EveryMinutes = minutes;
        }

        if (settings.Problem() is { } problem)
        {
            return Fail(error, problem);
        }

        var synced = BackupWitnessSettings.Normal(settings.SyncedFolder!);
        var vault = BackupWitnessSettings.Normal(settings.VaultDirectory!);
        settings.SyncedFolder = synced;
        settings.VaultDirectory = vault;
        try
        {
            Directory.CreateDirectory(vault);
            settings.Save(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(error, $"The backup witness was not set up: {ex.Message}");
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"The backup witness checks {synced} every {settings.EveryMinutes} minutes, and keeps the backups it finds whole in {vault}, within {settings.VaultQuotaGb} GB."));
        if (settings.DatabaseOnly)
        {
            output.WriteLine("It checks and keeps the backups' own files alone: in OneDrive › Settings › Account › Choose folders, sync only the backups' db folder to this PC.");
        }

        var latest = Path.Combine(synced, WitnessFormat.DbFolder, WitnessFormat.LatestFileName);
        if (!Directory.Exists(synced))
        {
            output.WriteLine($"OneDrive has not brought {synced} to this PC yet: sign in to OneDrive here with the account the server's backups go to.");
        }
        else if (File.Exists(latest) && files.IsOnlineOnly(latest))
        {
            output.WriteLine("Its files are online-only: right-click the folder, choose \"Always keep on this device\", or the witness cannot check them.");
        }

        return 0;
    }

    public static async Task<int> RestoreAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var (options, _) = Parse(args);
        var vaultDirectory = options.GetValueOrDefault("vault")
                             ?? BackupWitnessSettings.Load(AgentPaths.WitnessFileBeside(options.GetValueOrDefault("config") ?? AgentConfiguration.DefaultPath))?.VaultDirectory;
        if (vaultDirectory is null || !Path.IsPathFullyQualified(vaultDirectory) || !Directory.Exists(vaultDirectory))
        {
            return Fail(error, "Give the backup witness's vault with --vault, for example D:\\HC360-Vault.");
        }

        if (options.GetValueOrDefault("to") is not { } to || !Path.IsPathFullyQualified(to))
        {
            return Fail(error, "Give an empty folder to write the backup to with --to, for example D:\\HC360-Restore.");
        }

        var target = BackupWitnessSettings.Normal(to);
        var root = BackupWitnessSettings.Normal(vaultDirectory);
        if (BackupWitnessSettings.Within(target, root) || BackupWitnessSettings.Within(root, target))
        {
            return Fail(error, $"Write the backup outside the vault {root}.");
        }

        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            return Fail(error, $"{target} is not empty: give an empty folder, or one that is not there yet.");
        }

        var vault = BackupVault.Open(root);
        var sets = vault.ReadSets();
        var wanted = options.GetValueOrDefault("backup") ?? "latest";
        var set = wanted == "latest" ? sets.FirstOrDefault(s => vault.Damage(s) is null) : sets.FirstOrDefault(s => s.BackupId == wanted);
        if (set is null)
        {
            return Fail(error, sets.Count == 0
                ? $"The vault {root} holds no backup whole."
                : $"The vault holds no backup {wanted} whole; it holds {string.Join(", ", sets.Select(s => s.BackupId))}.");
        }

        var problems = await vault.RestoreAsync(set, target, ct);
        if (problems.Count > 0)
        {
            foreach (var problem in problems)
            {
                await error.WriteLineAsync(problem);
            }

            return Fail(error, $"Backup {set.BackupId} is not whole in the vault: write out another with --backup.");
        }

        var archive = Path.Combine(target, WitnessFormat.DbFolder, set.BackupId + ".hc360bak");
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"Backup {set.BackupId} is in {target}: {set.Files.Count} files, {BackupWitness.Gb(set.Bytes)}, each checked against the SHA-256 the vault took it in with."));
        if (set.DatabaseOnly)
        {
            await output.WriteLineAsync("It was kept without its documents (-BackupDatabaseOnly): the restore puts back the database, and the documents come from another copy.");
        }

        await output.WriteLineAsync($"Restore it on the server, or in a restore drill on another machine, with: .\\Restore-HC360.ps1 -BackupFile \"{archive}\"");
        return 0;
    }

    /// <summary><c>--name value</c> pairs and the switches <c>--off</c> and <c>--database-only</c> (case-insensitive names).</summary>
    internal static (Dictionary<string, string> Options, HashSet<string> Switches) Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var switches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Count; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var name = args[i][2..];
            if (SwitchNames.Contains(name))
            {
                switches.Add(name);
            }
            else if (i + 1 < args.Count)
            {
                options[name] = args[++i];
            }
        }

        return (options, switches);
    }

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        return 1;
    }
}
