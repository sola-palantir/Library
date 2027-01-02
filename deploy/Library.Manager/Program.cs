using System.Text.Json;
using Library.Execution;

namespace Library.Manager;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args.SequenceEqual(new[]{"review-access-renew-wizard"}))
        {
            if(!OperatingSystem.IsWindows())return 2;
            return InstalledReviewAccessRenewalWizard.Run();
        }
        if(args.SequenceEqual(new[]{"promotion-cancel-wizard"}))
        {
            if(!OperatingSystem.IsWindows())return 2;
            return InstalledPromotionWizard.RunCancel();
        }
        if(args.SequenceEqual(new[]{"promotion-wizard"})||args.SequenceEqual(new[]{"promotion-import-wizard"}))
        {
            if(!OperatingSystem.IsWindows())return 2;
            return InstalledPromotionWizard.Run(args[0]=="promotion-import-wizard");
        }
        if(args.SequenceEqual(new[]{"review-access-wizard"}))
        {
            if(!OperatingSystem.IsWindows())return 2;
            return InstalledReviewAccessWizard.Run();
        }
        if(args.Length==0||args.SequenceEqual(new[]{"candidate-wizard"}))
        {
            if(!OperatingSystem.IsWindows())return 2;
            return InstalledCandidateWizard.Run();
        }
        if(args.Length>0&&args[0] is "candidate-session" or "candidate-recovery-session")
            return ManagedCandidateSession.RunAsync(args).GetAwaiter().GetResult();
        if(args.Length>0&&args[0]=="candidate-open")
        {
            try
            {
                if(args.Length is not (6 or 7)||args.Length==7&&args[6]!="ordinary"||!int.TryParse(args[4],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var port))
                    throw new ArgumentException("Exact candidate-open arguments and separately approved installed catalog authority digest required.");
                return InstalledCandidateLauncher.Run(args[1],args[2],args[3],port,args[5],args.Length==7);
            }
            catch(RecoveryLaunchNativeException error)
            {Console.Error.WriteLine($"Installed candidate workspace native stage {error.Operation}, code {error.NativeCode}; no automatic retry.");return 2;}
            catch(Exception){Console.Error.WriteLine("Installed candidate workspace refused; no automatic retry.");return 2;}
        }
        if(args.Length>0&&args[0]=="recovery-open")
        {
            try
            {
                if(args.Length!=5||!int.TryParse(args[4],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var port))
                    throw new ArgumentException("Exact recovery-open arguments required.");
                return InstalledRecoveryLauncher.Run(args[1],args[2],args[3],port);
            }
            catch(RecoveryLaunchNativeException e)
            {Console.Error.WriteLine($"Installed recovery workspace refused at {e.Operation} (Win32 {e.NativeCode}); no automatic retry.");return 2;}
            catch(Exception){Console.Error.WriteLine("Installed recovery workspace refused; no automatic retry.");return 2;}
        }
        try
        {
            if (args.SequenceEqual(new[] { "--version" })) { Console.WriteLine(JsonSerializer.Serialize(ReleaseInfo.Describe())); return 0; }
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Operator management runs on Windows; Linux uses contract tests only.");
            if (args.Length < 2) throw new ArgumentException("Usage: install <new-home> <bundle> <manifest-sha256> [port] | update <home> <bundle> <manifest-sha256> | check-updates <home> [preview|stable] | update-from-github <home> preview <version> <approved-zip-sha256> | start|stop|status|recover|rollback <home> | restore <old-home> <new-home> <backup-id> [port] | approve-restore <home> <report-sha256>");
            var action = args[0];
            if (action == "restore")
            {
                if (args.Length is not (4 or 5)) throw new ArgumentException("Restore needs old home, new home, backup ID and optional localhost port.");
                using var source = new StateStore(args[1]); using var destination = new StateStore(args[2], true, args.Length == 5 ? int.Parse(args[4]) : 5080);
                new Coordinator(destination, new DockerRuntime(destination.Installation)).Restore(source, args[3]);
                Console.WriteLine($"Restored offline. Review {Path.Combine(destination.Home, "restore-review.json")} and restored-state before approve-restore. Nothing was started."); return 0;
            }
            if (action is "check-updates" or "update-from-github")
            {
                if ((action == "check-updates" && args.Length is not (2 or 3)) || (action == "update-from-github" && args.Length != 5))
                    throw new ArgumentException("Use check-updates <home> [preview|stable] or update-from-github <home> preview <version> <approved-zip-sha256>.");
                using var onlineStore = new StateStore(args[1]);
                var installed = onlineStore.Read() ?? throw new IOException("No managed installation.");
                using var http = GitHubReleases.CreateClient();
                var online = new GitHubReleases(http);
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(action == "check-updates" ? 2 : 30));
                if (action == "check-updates")
                {
                    Console.WriteLine(JsonSerializer.Serialize(online.Check(installed.Candidate.Version, args.Length == 3 ? args[2] : "preview", deadline.Token).GetAwaiter().GetResult(), Bundle.Json)); return 0;
                }
                OnlineUpdate.Apply(onlineStore, new DockerRuntime(onlineStore.Installation), online, args[2], args[3], args[4], deadline.Token).GetAwaiter().GetResult();
                return 0;
            }
            if (action is not ("install" or "update" or "start" or "stop" or "status" or "recover" or "rollback" or "backup" or "approve-restore")) throw new ArgumentException("Unknown action.");
            if (action is "install" or "update" && args.Length < 4) throw new ArgumentException("Bundle directory and trusted manifest hash required.");
            using var store = new StateStore(args[1], action == "install", args.Length == 5 ? int.Parse(args[4]) : 5080);
            var runtime = new DockerRuntime(store.Installation); var coordinator = new Coordinator(store, runtime, checkpoint: s => Console.WriteLine($"{s.Phase}: {s.Candidate.Version}"));
            switch (action)
            {
                case "install": case "update": coordinator.Apply(args[2], args[3]); break;
                case "start": coordinator.Start(); break;
                case "stop": coordinator.Stop(); break;
                case "recover": coordinator.Recover(); break;
                case "rollback": coordinator.Rollback(); break;
                case "backup": coordinator.Backup(); break;
                case "approve-restore": if (args.Length != 3) throw new ArgumentException("Exact restore report SHA-256 required."); coordinator.ApproveRestore(args[2]); break;
                case "status":
                    object api;
                    try { api = runtime.Status(); } catch (Exception e) { api = new { available = false, detail = e.Message }; }
                    Console.WriteLine(JsonSerializer.Serialize(new { update = store.Read(), api }, Bundle.Json)); break;
            }
            Console.WriteLine($"Library: http://127.0.0.1:{store.Installation.Port} — catalog/review mode, production and pairing off."); return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.ToString()); return 1; }
    }
}
