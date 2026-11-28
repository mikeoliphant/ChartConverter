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

            using var window = new LayoutWindow("ChartConverter v0.1.13", 1024, 720, layout);

            layout.RootUIElement = new MainInterface();

            window.Run();
        }
    }
}