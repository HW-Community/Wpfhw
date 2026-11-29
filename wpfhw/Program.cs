namespace wpfhw;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        NativePayload.Ensure();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
