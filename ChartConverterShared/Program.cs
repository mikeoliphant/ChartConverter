using System;
using UILayout;
using ChartConverter;

namespace ChartPlayer
{
    class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            MonoGameLayout layout = new MonoGameLayout();

            // The version this was built as (<Version> in ChartConverter.csproj)
            Version version = typeof(Program).Assembly.GetName().Version;

            using var window = new LayoutWindow("ChartConverter v" + version.ToString(3), 1024, 720, layout);

            layout.RootUIElement = new MainInterface();

            window.Run();
        }
    }
}