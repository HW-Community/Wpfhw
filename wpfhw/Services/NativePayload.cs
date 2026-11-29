using System.IO;
using System.Runtime.InteropServices;

namespace wpfhw;

/// <summary>
/// 自包含单 exe 不带外部 WPF native DLL。启动时把它们释放到可写目录，
/// 避免 .NET 单文件把整个运行时解压到 TEMP。
/// </summary>
internal static class NativePayload
{
    private static readonly string[] Files =
    {
        "D3DCompiler_47_cor3.dll",
        "PenImc_cor3.dll",
        "PresentationNative_cor3.dll",
        "vcruntime140_cor3.dll",
        "wpfgfx_cor3.dll"
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    public static void Ensure()
    {
        var assembly = typeof(NativePayload).Assembly;
        bool embedded = false;
        foreach (string name in Files)
        {
            if (assembly.GetManifestResourceInfo("wpfhw.Assets.Native." + name) != null)
            {
                embedded = true;
                break;
            }
        }
        if (!embedded) return;

        foreach (string dir in CandidateDirectories())
        {
            try
            {
                Directory.CreateDirectory(dir);
                foreach (string name in Files)
                {
                    using var resource = assembly.GetManifestResourceStream("wpfhw.Assets.Native." + name);
                    if (resource == null) continue;

                    using var buffer = new MemoryStream();
                    resource.CopyTo(buffer);
                    byte[] bytes = buffer.ToArray();

                    string path = Path.Combine(dir, name);
                    if (File.Exists(path) && new FileInfo(path).Length == bytes.Length)
                        continue;
                    File.WriteAllBytes(path, bytes);
                }

                SetDllDirectory(dir);
                return;
            }
            catch
            {
                // 换下一个可写目录。
            }
        }
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Wpfhw", "runtime");
        yield return AppContext.BaseDirectory;
    }
}
