using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SongFormat;

namespace ChartConverter
{
    public enum EAudioSyncStatus
    {
        /// <summary>An offset and a speed difference line it up</summary>
        Good,
        /// <summary>The same recording, but it strays too far from a line</summary>
        Uneven,
        /// <summary>Lined up, but not clearly enough to trust</summary>
        Weak,
        NoMatch,
        Failed
    }

    /// <summary>How a song's alternate audio lines up with its song.ogg</summary>
    public class AudioSyncResult
    {
        public string ArtistName { get; set; }
        public string SongName { get; set; }
        public string SongPath { get; set; }
        public string SongAudio { get; set; }
        public EAudioSyncStatus Status { get; set; }
        public AudioAlignment Alignment { get; set; }
        public double MainSeconds { get; set; }
        public double OtherSeconds { get; set; }

        /// <summary>
        /// How far apart the beats of the two arrangements are once lined up, as a check that doesn't depend on the audio (medians,
        /// null without beats). Offset is signed: the charts can be placed differently on the same audio.
        /// </summary>
        public double? BeatErrorSeconds { get; set; }
        public double? BeatOffsetSeconds { get; set; }

        public string Error { get; set; }
    }

    /// <summary>
    /// Lines up the audio of converted songs that have both a song.ogg and alternate audio (Rock Band's), so that the charts of each can
    /// be played with the other's. With SaveToSongs, writes how to their song.json files.
    /// </summary>
    public class AudioSync
    {
        // What counts as good
        const double MaxDeviationSeconds = 0.050;
        const double MinScore = 4;

        static readonly string[] excludedFiles = { "preview.ogg", "crowd.ogg" };

        /// <summary>
        /// Whether to write the result to each song.json: AudioTimeOffset, AudioTimeScale and AudioCentsOffset of the parts with the
        /// alternate audio (0 if it doesn't line up), and SongStem of the parts with the main audio, for playing them with the alternate audio
        /// </summary>
        public bool SaveToSongs { get; set; }

        /// <summary>Called after each song, from any thread, with how many are done and how many there are</summary>
        public Action<AudioSyncResult, int, int> ProgressAction { get; set; }

        readonly object saveLock = new();

        /// <summary>Lines up every song under a folder of artist folders</summary>
        public List<AudioSyncResult> Run(string songsPath)
        {
            List<string> songPaths = Directory.GetDirectories(songsPath).SelectMany(Directory.GetDirectories).Order().ToList();

            return Run(songPaths);
        }

        public List<AudioSyncResult> Run(IEnumerable<string> songPaths)
        {
            List<AudioSyncResult> songs = songPaths.SelectMany(FindAlternateAudio).ToList();

            int numDone = 0;

            // Leaves room for the rest of the computer
            ParallelOptions options = new() { MaxDegreeOfParallelism = Math.Max(1, (Environment.ProcessorCount * 3) / 4) };

            // One at a time, as they take different times
            var partitioner = System.Collections.Concurrent.Partitioner.Create(songs, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering);

            Parallel.ForEach(partitioner, options, song =>
            {
                try
                {
                    AlignSong(song);

                    if (SaveToSongs && (song.Status != EAudioSyncStatus.Failed))
                        SaveToSong(song);
                }
                catch (Exception ex)
                {
                    song.Status = EAudioSyncStatus.Failed;
                    song.Error = ex.Message;
                }

                ProgressAction?.Invoke(song, Interlocked.Increment(ref numDone), songs.Count);
            });

            return songs;
        }

        public static void WriteCsv(string path, IEnumerable<AudioSyncResult> results)
        {
            StringBuilder csv = new();

            csv.AppendLine("Status,Artist,Song,Offset (s),Scale,Speed difference (ppm),Pitch (cents),Pitch match,Deviation (ms),Max deviation (ms),Score,Matched (%)," +
                "Beat error (ms),Beat offset (ms),Main length (s),Other length (s),Song folder,Other audio,Error");

            foreach (AudioSyncResult result in results.OrderBy(r => r.Status).ThenBy(r => r.ArtistName).ThenBy(r => r.SongName))
            {
                AudioAlignment alignment = result.Alignment;

                string[] values =
                {
                    result.Status.ToString(),
                    result.ArtistName,
                    result.SongName,
                    Number(alignment?.Offset, "0.0000"),
                    Number(alignment?.Scale, "0.0000000"),
                    Number((alignment?.Scale - 1) * 1e6, "0"),
                    Number(alignment?.PitchCents, "0.00"),
                    Number(alignment?.PitchMatch, "0.00"),
                    Number(alignment?.DeviationSeconds * 1000, "0.0"),
                    Number(alignment?.MaxDeviationSeconds * 1000, "0.0"),
                    Number(alignment?.Score, "0.0"),
                    Number(alignment?.MatchedFraction * 100, "0"),
                    Number(result.BeatErrorSeconds * 1000, "0.0"),
                    Number(result.BeatOffsetSeconds * 1000, "0.0"),
                    Number(result.MainSeconds, "0.0"),
                    Number(result.OtherSeconds, "0.0"),
                    result.SongPath,
                    result.SongAudio,
                    result.Error
                };

                csv.AppendLine(string.Join(",", values.Select(Quote)));
            }

            // With a byte order mark, or Excel takes it for the system's code page
            File.WriteAllText(path, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        static string Number(double? value, string format) => value?.ToString(format, CultureInfo.InvariantCulture) ?? "";

        static string Quote(string value) => "\"" + (value ?? "").ReplaceLineEndings(" ").Replace("\"", "\"\"") + "\"";

        // One for each different audio folder its parts have
        static IEnumerable<AudioSyncResult> FindAlternateAudio(string songPath)
        {
            string jsonPath = Path.Combine(songPath, "song.json");
            FileInfo mainAudio = new(Path.Combine(songPath, "song.ogg"));

            if (!File.Exists(jsonPath) || !mainAudio.Exists || (mainAudio.Length == 0))
                return Enumerable.Empty<AudioSyncResult>();

            SongData song;

            try
            {
                song = Load<SongData>(jsonPath);
            }
            catch (Exception ex)
            {
                return new[] { new AudioSyncResult { SongPath = songPath, Status = EAudioSyncStatus.Failed, Error = ex.Message } };
            }

            return song.InstrumentParts.Select(p => p.SongAudio).Where(a => !string.IsNullOrEmpty(a)).Distinct().Select(audio => new AudioSyncResult
            {
                ArtistName = song.ArtistName,
                SongName = song.SongName,
                SongPath = songPath,
                SongAudio = audio
            }).ToList();
        }

        static T Load<T>(string path)
        {
            using FileStream stream = File.OpenRead(path);

            return JsonSerializer.Deserialize<T>(stream, SerializationUtil.CondensedSerializerOptions);
        }

        static void AlignSong(AudioSyncResult song)
        {
            // Couldn't be read
            if (song.Status == EAudioSyncStatus.Failed)
                return;

            List<string> otherFiles = GetAlternateFiles(song);

            if (otherFiles.Count == 0)
                throw new FileNotFoundException("No .ogg files in " + song.SongAudio);

            float[] main = AudioAligner.LoadMix(new[] { Path.Combine(song.SongPath, "song.ogg") });
            float[] other = AudioAligner.LoadMix(otherFiles);

            song.MainSeconds = (double)main.Length / AudioAligner.SampleRate;
            song.OtherSeconds = (double)other.Length / AudioAligner.SampleRate;

            using (AudioAligner aligner = new())
                song.Alignment = aligner.Align(main, other);

            if (song.Alignment == null)
            {
                song.Status = EAudioSyncStatus.NoMatch;

                return;
            }

            if (song.Alignment.Score < MinScore)
                song.Status = EAudioSyncStatus.Weak;
            else
                song.Status = (song.Alignment.DeviationSeconds <= MaxDeviationSeconds) ? EAudioSyncStatus.Good : EAudioSyncStatus.Uneven;

            CompareBeats(song);
        }

        // What sounds: not the preview or the crowd, which ChartPlayer leaves out too
        static List<string> GetAlternateFiles(AudioSyncResult song)
        {
            string path = Path.GetFullPath(Path.Combine(song.SongPath, song.SongAudio.Replace('\\', Path.DirectorySeparatorChar)));

            return Directory.GetFiles(path, "*.ogg").Where(f => !excludedFiles.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)).ToList();
        }

        void SaveToSong(AudioSyncResult result)
        {
            // Two results can be for one song
            lock (saveLock)
            {
                string jsonPath = Path.Combine(result.SongPath, "song.json");

                SongData song = Load<SongData>(jsonPath);

                bool isGood = result.Status == EAudioSyncStatus.Good;
                bool changed = false;

                foreach (SongInstrumentPart part in song.InstrumentParts.Where(p => p.SongAudio == result.SongAudio))
                {
                    // As it's written, with three decimals
                    float offset = isGood ? (float)Math.Round(result.Alignment.Offset, 3) : 0;
                    double scale = isGood ? Math.Round(result.Alignment.Scale, 8) : 0;
                    float cents = isGood ? (float)Math.Round(result.Alignment.PitchCents, 1) : 0;

                    changed |= (part.AudioTimeOffset != offset) || (part.AudioTimeScale != scale) || (part.AudioCentsOffset != cents);

                    part.AudioTimeOffset = offset;
                    part.AudioTimeScale = scale;
                    part.AudioCentsOffset = cents;
                }

                if (isGood)
                {
                    List<string> files = GetAlternateFiles(result).Select(Path.GetFileName).ToList();

                    foreach (SongInstrumentPart part in song.InstrumentParts.Where(p => string.IsNullOrEmpty(p.SongAudio)))
                    {
                        string stem = GetRockBandStem(part.InstrumentType, files);

                        changed |= part.SongStem != stem;

                        part.SongStem = stem;
                    }
                }

                if (!changed)
                    return;

                // Written beside it and then moved, so there is never a part of one
                string tempPath = jsonPath + ".tmp";

                try
                {
                    using (FileStream stream = File.Create(tempPath))
                        JsonSerializer.Serialize(stream, song, SerializationUtil.IndentedSerializerOptions);

                    File.Move(tempPath, jsonPath, overwrite: true);
                }
                finally
                {
                    File.Delete(tempPath);
                }
            }
        }

        // The pattern for an instrument's stem in Rock Band audio, or null if it has none
        static string GetRockBandStem(ESongInstrumentType instrumentType, List<string> files)
        {
            // Rock Band's "rhythm" is the bass
            string name = instrumentType switch
            {
                ESongInstrumentType.LeadGuitar => "guitar",
                ESongInstrumentType.RhythmGuitar => "guitar",
                ESongInstrumentType.BassGuitar => "rhythm",
                ESongInstrumentType.Vocals => "vocals",
                _ => null
            };

            if (name == null)
                return null;

            int numStems = files.Count(f => f.StartsWith(name, StringComparison.OrdinalIgnoreCase));

            // A song without stems can have all of its audio in guitar.ogg
            if ((numStems == 0) || (numStems == files.Count))
                return null;

            return name + "*.ogg";
        }

        static void CompareBeats(AudioSyncResult song)
        {
            // Only Rock Band arrangements have a name so far
            double[] mainBeats = LoadBeats(Path.Combine(song.SongPath, "arrangement.json"));
            double[] otherBeats = LoadBeats(Path.Combine(song.SongPath, "rbarrangement.json"));

            if ((mainBeats.Length < 2) || (otherBeats.Length < 2))
                return;

            double[] mapped = mainBeats.Select(song.Alignment.ToOtherTime).ToArray();

            // One can have twice the beats of the other, so from the one with fewer
            double[] forward = Differences(mapped, otherBeats);
            double[] backward = Differences(otherBeats, mapped).Select(d => -d).ToArray();

            if ((forward.Length == 0) || (backward.Length == 0))
                return;

            double[] closest = (Median(forward.Select(Math.Abs)) <= Median(backward.Select(Math.Abs))) ? forward : backward;

            song.BeatErrorSeconds = Median(closest.Select(Math.Abs));
            song.BeatOffsetSeconds = Median(closest);
        }

        static double[] LoadBeats(string path)
        {
            if (!File.Exists(path))
                return Array.Empty<double>();

            return Load<SongStructure>(path).Beats.Select(b => (double)b.TimeOffset).Order().ToArray();
        }

        // From each time to the closest of the others, for those within them
        static double[] Differences(double[] times, double[] others)
        {
            return times.Where(t => (t >= others[0]) && (t <= others[^1])).Select(t =>
            {
                int index = Array.BinarySearch(others, t);

                if (index >= 0)
                    return 0;

                int next = Math.Min(~index, others.Length - 1);
                int previous = Math.Max(next - 1, 0);

                return ((t - others[previous]) < (others[next] - t)) ? (t - others[previous]) : (t - others[next]);
            }).ToArray();
        }

        static double Median(IEnumerable<double> values)
        {
            double[] sorted = values.Order().ToArray();

            return sorted[sorted.Length / 2];
        }
    }
}
