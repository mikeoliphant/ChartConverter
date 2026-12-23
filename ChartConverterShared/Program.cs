using System;
using UILayout;
using UILayout.Windowing;
using ChartConverter;

namespace ChartPlayer
{
    class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            ConverterLayout layout = new ConverterLayout();

            // The version this was built as (<Version> in ChartConverter.csproj)
            Version version = typeof(Program).Assembly.GetName().Version;

            using var window = new LayoutWindow("ChartConverter v" + version.ToString(3), 1024, 720, layout);

            MainInterface mainInterface = new MainInterface();

            layout.RootUIElement = layout.Interface = mainInterface;

            // While converting, the close button asks first
            window.CloseRequested += mainInterface.CanClose;

            // The close it asked for, between frames
            bool closed = false;

            using WindowTimer closeTimer = WindowLoop.StartTimer(TimeSpan.FromMilliseconds(100), delegate
            {
                if (!mainInterface.CloseWanted || closed)
                    return;

                closed = true;

                window.Close();
            });

            window.Run();

            mainInterface.SaveOptions();
        }
    }

    /// <summary>The window's layout, updating the interface every frame.</summary>
    class ConverterLayout : GpuLayout
    {
        public MainInterface Interface { get; set; }

        public override void Update(float secondsElapsed)
        {
            base.Update(secondsElapsed);

            Interface?.Update();
        }
    }
}
