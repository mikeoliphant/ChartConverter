using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ChartConverter
{
    /// <summary>
    /// A conversion run, on a thread of its own. It doesn't touch the interface, which reads how it's going from here.
    /// </summary>
    public class SongConversion
    {
        readonly string outputPath;
        readonly bool copyRockBandAudio;

        // Copies, as the lists can be edited while it runs
        readonly List<string> psarcFiles = new();
        readonly List<string> psarcFolders = new();
        readonly List<string> rockBandFolders = new();

        readonly object stateLock = new();
        readonly List<(string What, string Reason)> problems = new();

        int songCount;
        string currentSong = "";

        volatile bool stopRequested;
        volatile bool isRunning;

        /// <summary>Converts what the options say to.</summary>
        public SongConversion(ConvertOptions options)
        {
            outputPath = options.SongOutputPath;
            copyRockBandAudio = options.CopyRockBandAudio;

            if (options.ConvertPsarc)
            {
                psarcFiles.AddRange(options.PsarcFiles);
                psarcFolders.AddRange(options.PsarcFolders);
            }

            if (options.ConvertRockBand)
                rockBandFolders.AddRange(options.RockBandFolders);
        }

        /// <summary>Converts only the psarc files in a folder, whatever the options say to convert.</summary>
        public SongConversion(ConvertOptions options, string psarcFolder)
        {
            outputPath = options.SongOutputPath;

            psarcFolders.Add(psarcFolder);
        }

        public bool IsRunning => isRunning;

        /// <summary>Whether it was asked to stop. It does before the next song.</summary>
        public bool StopRequested => stopRequested;

        /// <summary>The songs started so far.</summary>
        public int SongCount
        {
            get { lock (stateLock) return songCount; }
        }

        public string CurrentSong
        {
            get { lock (stateLock) return currentSong; }
        }

        public int ProblemCount
        {
            get { lock (stateLock) return problems.Count; }
        }

        /// <summary>The first problems: what couldn't be converted, and why.</summary>
        public List<(string What, string Reason)> GetProblems(int maxProblems)
        {
            lock (stateLock) return problems.Take(maxProblems).ToList();
        }

        public void Start()
        {
            isRunning = true;

            Task.Run(() =>
            {
                try
                {
                    Convert();
                }
                catch (Exception ex)
                {
                    AddProblem("Conversion", ex);
                }

                isRunning = false;
            });
        }

        public void Stop()
        {
            stopRequested = true;
        }

        void Convert()
        {
            PsarcExporter exporter = new(outputPath)
            {
                OverwriteAudio = false,
                OverwriteData = true,
                UpdateAction = (artistName, songName, songDir) => NextSong(artistName + " - " + songName) ? EConvertOption.Continue : EConvertOption.Abort,
                ErrorAction = AddProblem
            };

            if (!ConvertEach(psarcFiles, exporter.ConvertPsarc))
                return;

            if (!ConvertEach(psarcFolders, exporter.ConvertFolder))
                return;

            RockBandConverter converter = new(outputPath, copyRockBandAudio)
            {
                UpdateAction = NextSong,
                ErrorAction = AddProblem
            };

            ConvertEach(rockBandFolders, converter.ConvertAll);
        }

        // False if it was stopped
        bool ConvertEach(List<string> paths, Func<string, bool> convert)
        {
            foreach (string path in paths)
            {
                try
                {
                    if (!convert(path))
                        return false;
                }
                catch (Exception ex)
                {
                    AddProblem(path, ex);
                }
            }

            return true;
        }

        // False to stop
        bool NextSong(string name)
        {
            if (stopRequested)
                return false;

            lock (stateLock)
            {
                songCount++;
                currentSong = name;
            }

            return true;
        }

        void AddProblem(string what, Exception ex)
        {
            Console.WriteLine(what + ": " + ex);

            lock (stateLock) problems.Add((what, ex.Message));
        }
    }
}
