using System.Diagnostics;
using SynToolkit.Services.GpuDrivers;

internal static class DriverSignatureTests
{
    /// <summary>Uses dotnet.exe, which carries Microsoft's own signature, so no NVIDIA file is needed.</summary>
    public static void OnlyValidNvidiaSignaturesPass()
    {
        string signed = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        if (!File.Exists(signed))
        {
            signed = Process.GetProcessesByName("dotnet").Select(process => process.MainModule?.FileName).OfType<string>().First();
        }

        string directory = Directory.CreateTempSubdirectory("SynToolkit-tests-").FullName;
        try
        {
            Rejects(signed, "unexpected publisher");

            byte[] bytes = File.ReadAllBytes(signed);
            bytes[bytes.Length / 3] ^= 0xFF;
            string changed = Path.Combine(directory, "changed.exe");
            File.WriteAllBytes(changed, bytes);
            Rejects(changed, "invalid or untrusted digital signature");

            string unsigned = Path.Combine(directory, "unsigned.exe");
            File.WriteAllText(unsigned, "not a program");
            Rejects(unsigned, "invalid or untrusted digital signature");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Rejects(string path, string reason)
    {
        try
        {
            GpuDriverService.EnsureTrustedNvidiaInstaller(path);
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains(reason, StringComparison.Ordinal))
        {
            return;
        }

        throw new Exception($"{Path.GetFileName(path)} must be rejected: {reason}.");
    }
}
