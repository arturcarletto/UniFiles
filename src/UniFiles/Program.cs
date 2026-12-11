using System.Runtime.InteropServices;

namespace UniFiles;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        const uint SystemAndApplicationDlls = 0x0800 | 0x0200;
        const uint SuppressWindowsFaultReporting = 0x0001 | 0x0002 | 0x8000;
        SetErrorMode(SuppressWindowsFaultReporting);
        if (!SetDefaultDllDirectories(SystemAndApplicationDlls))
        {
            Environment.ExitCode = 2;
            return;
        }
        if (args is ["--build-info"])
        {
            using var output = new StreamWriter(Console.OpenStandardOutput());
            output.WriteLine(Environment.Version);
            return;
        }
        if (args is ["--update-key-id"])
        {
            try
            {
                using var output = new StreamWriter(Console.OpenStandardOutput());
                output.WriteLine(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(UpdateManifest.PublicKey())));
            }
            catch { Environment.ExitCode = 2; }
            return;
        }
        if (args is ["--apply-update", var pid, var ticks])
        {
            try { UpdateInstaller.Apply(int.Parse(pid), long.Parse(ticks)); }
            catch (Exception)
            {
                MessageBox.Show("Não foi possível concluir a atualização. A versão anterior e os arquivos de recuperação foram preservados sempre que possível. Abra o UniFiles original ou solicite auxílio da TI.", "UniFiles", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Environment.ExitCode = 2;
            }
            return;
        }
        if (args is ["--reduce-worker"])
        {
            ReductionWorker.Run();
            return;
        }
        ApplicationConfiguration.Initialize();
        var window = new MainWindow();
        if (args is ["--update-complete", var stage])
            window.Shown += async (_, _) =>
            {
                try { await UpdateInstaller.CleanupCompleted(stage); } catch { /* No document or application data is deleted on failure. */ }
            };
        Application.Run(window);
    }

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint flags);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SetErrorMode(uint mode);
}
