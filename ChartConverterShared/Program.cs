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
            // Without a window
            if ((args.Length > 0) && ((args[0] == "--sync-audio") || (args[0] == "--sync-report")))
            {
                SyncAudio(args);

                return;
            }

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

        // Lines up songs' Rocksmith and Rock Band audio. --sync-report only writes the report; --sync-audio changes the songs too.
        static void SyncAudio(string[] args)
        {
            if (args.Length != 3)
            {
                Console.WriteLine("Usage: ChartConverter --sync-audio|--sync-report <song output folder> <report.csv>");

                Environment.ExitCode = 1;

                return;
            }

            AudioSync sync = new()
            {
                SaveToSongs = args[0] == "--sync-audio",
                ProgressAction = (song, numDone, numSongs) =>
                    Console.WriteLine(numDone + "/" + numSongs + " " + song.Status + ": " + song.ArtistName + " - " + song.SongName)
            };

            AudioSync.WriteCsv(args[2], sync.Run(args[1]));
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
