using System.IO;
using System.Runtime.InteropServices;

namespace wpfhw.Services;

/// <summary>
/// 框架依赖单文件发布时，WebView2Loader.dll 不会再作为独立文件出现在目录里。
/// 这里从程序集资源释放到可写目录，并把该目录加入 DLL 搜索路径，登录窗口仍可正常用 WebView2。
/// </summary>
internal static class WebView2LoaderBootstrap
{
    private const string ResourceName = "wpfhw.Assets.WebView2Loader.dll";
    private static bool _initialized;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    public static void Ensure()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            using var resource = typeof(WebView2LoaderBootstrap).Assembly
                .GetManifestResourceStream(ResourceName);
            if (resource == null) return;

            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            byte[] bytes = buffer.ToArray();

            foreach (string dir in CandidateDirectories())
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    string path = Path.Combine(dir, "WebView2Loader.dll");
                    if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length)
                        File.WriteAllBytes(path, bytes);

                    SetDllDirectory(dir);
                    return;
                }
                catch
                {
                    // 换下一个可写目录。
                }
            }
        }
        catch
        {
            // 登录窗口会给出更具体的 WebView2 错误，这里不阻断启动。
        }
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "WebView2");
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Wpfhw", "WebView2");
    }
}
