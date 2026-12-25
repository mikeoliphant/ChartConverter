using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AudioDecode;
using AudioDsp;

namespace ChartConverter
{
    /// <summary>
    /// How one recording of a song lines up with another: otherTime = Offset + (Scale * mainTime), in seconds
    /// </summary>
    public class AudioAlignment
    {
        public double Offset { get; set; }
        public double Scale { get; set; }

        /// <summary>
        /// How far the audio strays from that line: 95% of what matches clearly by no more than this. What only one recording has (an
        /// intro, a longer fade out) doesn't count.
        /// </summary>
        public double DeviationSeconds { get; set; }
        public double MaxDeviationSeconds { get; set; }

        /// <summary>How clearly the two match, as the median over the song. Unrelated audio gives a little under 3.</summary>
        public double Score { get; set; }

        /// <summary>The part of the song that matches clearly, from 0 to 1</summary>
        public double MatchedFraction { get; set; }

        /// <summary>
        /// How much higher the other recording sounds, measured. Usually what its speed gives, but not if it was stretched or tuned.
        /// </summary>
        public double PitchCents { get; set; }

        /// <summary>How well the spectra match at that pitch, from 0 to 1. Too low, and PitchCents is what the speed gives.</summary>
        public double PitchMatch { get; set; }

        public double ToOtherTime(double mainTime) => Offset + (Scale * mainTime);
        public double ToMainTime(double otherTime) => (otherTime - Offset) / Scale;
    }

    /// <summary>
    /// Finds how two recordings of a song line up, by phase correlation (GCC-PHAT): pieces of the main one are looked for in
    /// all of the other, the line most of them agree on is taken, and then the whole song is followed closely along it.
    /// Not thread safe: use one for each thread.
    /// </summary>
    public class AudioAligner : IDisposable
    {
        /// <summary>The sample rate of the audio it takes</summary>
        public const int SampleRate = 11025;

        const int WindowSamples = 4 * SampleRate;
        const double WindowSeconds = (double)WindowSamples / SampleRate;

        const double MinFrequency = 80;
        const double MaxFrequency = 4500;

        const float MinWindowRms = 0.002f;

        // The search in the whole song
        const int CoarseFftSize = 1 << 17;
        const int NumCoarseWindows = 28;
        const int PeaksPerWindow = 3;
        const int MinAgreeingWindows = 5;
        const double CoarseTolerance = 0.06;
        const double MinCoarseSpan = 20;

        // The most the speeds can differ
        const double MaxDrift = 0.01;

        // Following it closely: up to this far either way, in steps of a millisecond
        const int FineFftSize = 1 << 16;
        const int FineRangeMs = 300;
        const int NumFineLags = (2 * FineRangeMs) + 1;
        const int FineRangeSamples = (FineRangeMs * SampleRate) / 1000;
        const double FineHopSeconds = 2;
        const int MinFineWindows = 10;

        // The path through those: a millisecond's change from one window to the next costs a little, and a jump (an edit) a fixed
        // amount, in the units of the scores
        const int MaxPathStep = 25;
        const double PathStepCost = 0.35;
        const double PathJumpCost = 12;

        const double ClearScore = 4.5;

        // A window that matches this well on the line, compared to where it matches best, is on it: what repeats, or is mixed
        // differently, can match a little better beside it
        const double OnLineSeconds = 0.005;
        const double OnLineScoreRatio = 0.5;

        // The line is settled when neither end of it moves by more
        const double SettledSeconds = 0.0005;
        const int MaxPasses = 6;

        // Pitch: spectra of long windows, at frequencies a cent apart
        const int PitchWindowSamples = 1 << 16;
        const double PitchHopSeconds = 4;
        const double MinPitchFrequency = 200;
        const int NumPitchCents = 4200;
        const int PitchRangeCents = 60;
        const double MinPitchMatch = 0.1;

        readonly RealFFT<float> coarseFft = new();
        readonly RealFFT<float> fineFft = new();
        readonly float[] hann = new float[WindowSamples];

        public AudioAligner()
        {
            coarseFft.Init(CoarseFftSize);
            fineFft.Init(FineFftSize);

            for (int i = 0; i < WindowSamples; i++)
                hann[i] = (float)(0.5 - (0.5 * Math.Cos((2 * Math.PI * i) / (WindowSamples - 1))));
        }

        public void Dispose()
        {
            coarseFft.Dispose();
            fineFft.Dispose();

            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Loads files as they sound together, as mono at SampleRate
        /// </summary>
        public static float[] LoadMix(IEnumerable<string> paths)
        {
            const int BlockFrames = 32768;

            List<float> mix = new();

            foreach (string path in paths)
            {
                using AudioDecoder decoder = new(path);
                using Resampler<float> resampler = new();

                resampler.Init(decoder.SampleRate, SampleRate, BlockFrames, ResamplerOptions.Default);

                float[] frames = new float[BlockFrames * decoder.Channels];
                float[] mono = new float[BlockFrames];
                float[] resampled = new float[resampler.GetMaxOutputSamples(BlockFrames)];

                // The resampler's delay comes off the start
                int position = -(int)Math.Round(resampler.GetLatencySamples());

                int framesRead;

                while ((framesRead = decoder.Read(frames)) > 0)
                {
                    for (int i = 0; i < framesRead; i++)
                    {
                        float sum = 0;

                        for (int channel = 0; channel < decoder.Channels; channel++)
                            sum += frames[(i * decoder.Channels) + channel];

                        mono[i] = sum / decoder.Channels;
                    }

                    int count = resampler.Process(mono.AsSpan(0, framesRead), resampled);

                    for (int i = 0; i < count; i++, position++)
                    {
                        if (position < 0)
                            continue;

                        if (position < mix.Count)
                            mix[position] += resampled[i];
                        else
                            mix.Add(resampled[i]);
                    }
                }
            }

            return mix.ToArray();
        }

        /// <summary>
        /// Lines up two recordings, or returns null if they don't seem to be the same one
        /// </summary>
        public AudioAlignment Align(float[] main, float[] other)
        {
            if (!FindLine(main, other, out double offset, out double scale))
                return null;

            AudioAlignment best = null;

            // Along a better line each time, so the speeds match within each window, until it settles. The first is too rough to keep.
            for (int pass = 0; pass < MaxPasses; pass++)
            {
                List<FinePoint> points = Follow(main, other, offset, scale);

                List<FinePoint> clearPoints = points.Where(p => p.IsClear).ToList();

                if (clearPoints.Count < MinFineWindows)
                    break;

                double lastOffset = offset;
                double lastScale = scale;

                FitLine(clearPoints, out offset, out scale);

                if (Math.Abs(scale - 1) > (MaxDrift * 1.5))
                    break;

                if (pass == 0)
                    continue;

                AudioAlignment alignment = Measure(points, offset, scale);

                if ((best == null) || (alignment.DeviationSeconds < best.DeviationSeconds))
                    best = alignment;

                double startChange = offset - lastOffset;
                double endChange = startChange + ((scale - lastScale) * main.Length / SampleRate);

                if (Math.Max(Math.Abs(startChange), Math.Abs(endChange)) < SettledSeconds)
                    break;
            }

            if (best != null)
                MeasurePitch(main, other, best);

            return best;
        }

        // Compares the spectra of the same moments in both, shifted a cent at a time
        void MeasurePitch(float[] main, float[] other, AudioAlignment alignment)
        {
            double[] products = new double[(2 * PitchRangeCents) + 1];
            double mainEnergy = 0;
            double otherEnergy = 0;

            for (double mainTime = 0; ; mainTime += PitchHopSeconds)
            {
                int mainStart = (int)(mainTime * SampleRate);
                int otherStart = (int)(alignment.ToOtherTime(mainTime) * SampleRate);

                if (((mainStart + PitchWindowSamples) > main.Length) || ((otherStart + PitchWindowSamples) > other.Length))
                    break;

                if (otherStart < 0)
                    continue;

                float[] mainSpectrum = GetPitchSpectrum(main, mainStart);
                float[] otherSpectrum = GetPitchSpectrum(other, otherStart);

                for (int i = PitchRangeCents; i < (NumPitchCents - PitchRangeCents); i++)
                {
                    mainEnergy += mainSpectrum[i] * mainSpectrum[i];
                    otherEnergy += otherSpectrum[i] * otherSpectrum[i];
                }

                for (int shift = 0; shift < products.Length; shift++)
                {
                    float sum = 0;

                    for (int i = PitchRangeCents; i < (NumPitchCents - PitchRangeCents); i++)
                        sum += mainSpectrum[i] * otherSpectrum[i + shift - PitchRangeCents];

                    products[shift] += sum;
                }
            }

            int highest = Array.IndexOf(products, products.Max());

            alignment.PitchMatch = ((mainEnergy > 0) && (otherEnergy > 0)) ? (products[highest] / Math.Sqrt(mainEnergy * otherEnergy)) : 0;

            // Not at an end: then the peak isn't in the range
            if ((alignment.PitchMatch < MinPitchMatch) || (highest == 0) || (highest == (products.Length - 1)))
            {
                alignment.PitchCents = -1200 * Math.Log2(alignment.Scale);

                return;
            }

            // Between the cents: the top of the parabola through the highest and the two beside it
            double before = products[highest - 1];
            double after = products[highest + 1];
            double curve = before - (2 * products[highest]) + after;

            alignment.PitchCents = highest - PitchRangeCents + ((curve < 0) ? (0.5 * (before - after) / curve) : 0);
        }

        // The log spectrum of a window, a cent apart from MinPitchFrequency, less its average around each: what's left is the notes
        float[] GetPitchSpectrum(float[] audio, int start)
        {
            const int AverageRange = 60;

            float[] samples = new float[CoarseFftSize];
            SpectrumBin<float>[] spectrum = new SpectrumBin<float>[coarseFft.NumBins];

            for (int i = 0; i < PitchWindowSamples; i++)
                samples[i] = audio[start + i] * (float)(0.5 - (0.5 * Math.Cos((2 * Math.PI * i) / (PitchWindowSamples - 1))));

            coarseFft.Forward(samples, spectrum);

            double[] sums = new double[NumPitchCents + 1];
            float[] levels = new float[NumPitchCents];

            for (int i = 0; i < NumPitchCents; i++)
            {
                double bin = MinPitchFrequency * Math.Pow(2, i / 1200.0) * CoarseFftSize / SampleRate;
                int index = (int)bin;
                double fraction = bin - index;

                levels[i] = (float)Math.Log(((1 - fraction) * GetMagnitude(spectrum[index])) + (fraction * GetMagnitude(spectrum[index + 1])) + 1e-3);

                sums[i + 1] = sums[i] + levels[i];
            }

            float[] result = new float[NumPitchCents];

            for (int i = 0; i < NumPitchCents; i++)
            {
                int first = Math.Max(0, i - AverageRange);
                int end = Math.Min(NumPitchCents, i + AverageRange + 1);

                result[i] = levels[i] - (float)((sums[end] - sums[first]) / (end - first));
            }

            return result;
        }

        static double GetMagnitude(SpectrumBin<float> bin) => Math.Sqrt((bin.Real * bin.Real) + (bin.Imaginary * bin.Imaginary));

        record struct CoarsePeak(int Window, double MainTime, double OtherTime, double Score);

        // LineTime and LineScore: the best match close to the line that was followed
        record struct FinePoint(double MainTime, double OtherTime, double Score, double LineTime, double LineScore)
        {
            public bool IsClear => Score >= ClearScore;
            public bool IsOnLine => (LineScore >= ClearScore) && (LineScore >= (Score * OnLineScoreRatio));
        }

        static AudioAlignment Measure(List<FinePoint> points, double offset, double scale)
        {
            double[] deviations = points.Where(p => p.IsClear)
                .Select(p => Math.Abs((p.IsOnLine ? p.LineTime : p.OtherTime) - offset - (scale * p.MainTime))).Order().ToArray();
            double[] scores = points.Select(p => p.Score).Order().ToArray();

            return new AudioAlignment
            {
                Offset = offset,
                Scale = scale,
                DeviationSeconds = deviations[(int)((deviations.Length - 1) * 0.95)],
                MaxDeviationSeconds = deviations[^1],
                Score = scores[scores.Length / 2],
                MatchedFraction = (double)scores.Count(s => s >= ClearScore) / scores.Length
            };
        }

        // Looks for windows of the main audio in all of the other, and finds the line most of them agree on
        bool FindLine(float[] main, float[] other, out double offset, out double scale)
        {
            offset = 0;
            scale = 1;

            if ((main.Length < (WindowSamples * 4)) || (other.Length < (WindowSamples * 4)))
                return false;

            const int lagsPerBlock = CoarseFftSize - WindowSamples;

            float[] samples = new float[CoarseFftSize];

            List<SpectrumBin<float>[]> blocks = new();

            for (int start = 0; start < (other.Length - WindowSamples); start += lagsPerBlock)
            {
                Array.Clear(samples);
                Array.Copy(other, start, samples, 0, Math.Min(CoarseFftSize, other.Length - start));

                SpectrumBin<float>[] block = new SpectrumBin<float>[coarseFft.NumBins];

                coarseFft.Forward(samples, block);

                blocks.Add(block);
            }

            List<CoarsePeak> peaks = new();

            SpectrumBin<float>[] window = new SpectrumBin<float>[coarseFft.NumBins];
            SpectrumBin<float>[] product = new SpectrumBin<float>[coarseFft.NumBins];
            float[] correlation = new float[CoarseFftSize];

            for (int w = 0; w < NumCoarseWindows; w++)
            {
                int start = (int)(((long)(main.Length - WindowSamples) * w) / (NumCoarseWindows - 1));

                if (!LoadWindow(main, start, samples))
                    continue;

                coarseFft.Forward(samples, window);

                List<CoarsePeak> windowPeaks = new();

                for (int b = 0; b < blocks.Count; b++)
                {
                    PhaseCorrelate(window, blocks[b], product);

                    coarseFft.Inverse(product, correlation);

                    double sumSquares = 0;
                    float highest = 0;
                    int highestLag = 0;

                    for (int lag = 0; lag < lagsPerBlock; lag++)
                    {
                        float value = Math.Abs(correlation[lag]);

                        sumSquares += value * value;

                        if (value > highest)
                        {
                            highest = value;
                            highestLag = lag;
                        }
                    }

                    if (sumSquares == 0)
                        continue;

                    double otherStart = ((double)b * lagsPerBlock) + highestLag;

                    windowPeaks.Add(new CoarsePeak(w, (double)start / SampleRate, otherStart / SampleRate,
                        highest / Math.Sqrt(sumSquares / lagsPerBlock)));
                }

                peaks.AddRange(windowPeaks.OrderByDescending(p => p.Score).Take(PeaksPerWindow));
            }

            List<CoarsePeak> agreeing = FindAgreeing(peaks);

            if (agreeing.Count < MinAgreeingWindows)
                return false;

            // Window starts here, not centers: the same line
            FitLine(agreeing.Select(p => new FinePoint(p.MainTime, p.OtherTime, p.Score, p.OtherTime, p.Score)).ToList(), out offset, out scale);

            // Few windows close together can give a slope that's far off
            scale = Math.Clamp(scale, 1 - MaxDrift, 1 + MaxDrift);

            return true;
        }

        // Tries the line through every pair of peaks. One peak from each window at most.
        static List<CoarsePeak> FindAgreeing(List<CoarsePeak> peaks)
        {
            List<CoarsePeak> best = new();
            double bestScore = 0;

            for (int i = 0; i < peaks.Count; i++)
            {
                for (int j = i + 1; j < peaks.Count; j++)
                {
                    double span = peaks[j].MainTime - peaks[i].MainTime;

                    if (span < MinCoarseSpan)
                        continue;

                    double scale = (peaks[j].OtherTime - peaks[i].OtherTime) / span;

                    if (Math.Abs(scale - 1) > MaxDrift)
                        continue;

                    double offset = peaks[i].OtherTime - (scale * peaks[i].MainTime);

                    List<CoarsePeak> agreeing = peaks.Where(p => Math.Abs(p.OtherTime - offset - (scale * p.MainTime)) < CoarseTolerance)
                        .GroupBy(p => p.Window).Select(g => g.MaxBy(p => p.Score)).ToList();

                    double score = agreeing.Sum(p => p.Score);

                    if (score > bestScore)
                    {
                        best = agreeing;
                        bestScore = score;
                    }
                }
            }

            return best;
        }

        // Correlates overlapping windows near the line, and finds the path through them that matches best without moving much
        List<FinePoint> Follow(float[] main, float[] other, double offset, double scale)
        {
            float[] samples = new float[FineFftSize];
            SpectrumBin<float>[] window = new SpectrumBin<float>[fineFft.NumBins];
            SpectrumBin<float>[] segment = new SpectrumBin<float>[fineFft.NumBins];
            SpectrumBin<float>[] product = new SpectrumBin<float>[fineFft.NumBins];
            float[] correlation = new float[FineFftSize];

            List<double> starts = new();
            List<float[]> lagScores = new();
            List<float[]> lagSamples = new();

            for (int start = 0; start < (main.Length - WindowSamples); start += (int)(FineHopSeconds * SampleRate))
            {
                double startTime = (double)start / SampleRate;

                double otherStart = offset + (scale * startTime);

                if ((otherStart < 0) || ((otherStart + (scale * WindowSeconds)) > ((double)other.Length / SampleRate)))
                    continue;

                if (!LoadWindow(main, start, samples))
                    continue;

                fineFft.Forward(samples, window);

                // The other audio, at the main one's speed
                Array.Clear(samples);

                for (int i = 0; i < (WindowSamples + (2 * FineRangeSamples)); i++)
                    samples[i] = Interpolate(other, (offset * SampleRate) + (scale * (start + i - FineRangeSamples)));

                fineFft.Forward(samples, segment);

                PhaseCorrelate(window, segment, product);

                fineFft.Inverse(product, correlation);

                double sumSquares = 0;

                for (int lag = 0; lag <= (2 * FineRangeSamples); lag++)
                    sumSquares += correlation[lag] * correlation[lag];

                if (sumSquares == 0)
                    continue;

                float gain = (float)(1 / Math.Sqrt(sumSquares / ((2 * FineRangeSamples) + 1)));

                // The highest in each millisecond, and where it is
                float[] scores = new float[NumFineLags];
                float[] positions = new float[NumFineLags];

                for (int lag = 0; lag <= (2 * FineRangeSamples); lag++)
                {
                    int bin = Math.Clamp((int)Math.Round(((lag - FineRangeSamples) * 1000.0) / SampleRate) + FineRangeMs, 0, NumFineLags - 1);

                    float value = Math.Abs(correlation[lag]) * gain;

                    if (value > scores[bin])
                    {
                        scores[bin] = value;
                        positions[bin] = lag - FineRangeSamples;
                    }
                }

                starts.Add(startTime);
                lagScores.Add(scores);
                lagSamples.Add(positions);
            }

            if (starts.Count == 0)
                return new List<FinePoint>();

            int[] path = FindPath(lagScores);

            List<FinePoint> points = new();

            for (int i = 0; i < path.Length; i++)
            {
                double center = starts[i] + (WindowSeconds / 2);
                double lagSeconds = lagSamples[i][path[i]] / SampleRate;

                int onLineMs = (int)(OnLineSeconds * 1000);
                int lineLag = FineRangeMs - onLineMs;

                for (int lag = lineLag + 1; lag <= (FineRangeMs + onLineMs); lag++)
                {
                    if (lagScores[i][lag] > lagScores[i][lineLag])
                        lineLag = lag;
                }

                double lineSeconds = lagSamples[i][lineLag] / SampleRate;

                points.Add(new FinePoint(center, offset + (scale * (center + lagSeconds)), lagScores[i][path[i]],
                    offset + (scale * (center + lineSeconds)), lagScores[i][lineLag]));
            }

            return points;
        }

        // The highest total score, less the costs of moving (Viterbi)
        static int[] FindPath(List<float[]> scores)
        {
            double[] totals = scores[0].Select(s => (double)s).ToArray();

            List<int[]> cameFrom = new();

            for (int i = 1; i < scores.Count; i++)
            {
                double[] newTotals = new double[NumFineLags];
                int[] from = new int[NumFineLags];

                int highest = Array.IndexOf(totals, totals.Max());

                for (int lag = 0; lag < NumFineLags; lag++)
                {
                    double best = totals[highest] - PathJumpCost;
                    int bestFrom = highest;

                    int last = Math.Min(NumFineLags - 1, lag + MaxPathStep);

                    for (int previous = Math.Max(0, lag - MaxPathStep); previous <= last; previous++)
                    {
                        double total = totals[previous] - (Math.Abs(lag - previous) * PathStepCost);

                        if (total > best)
                        {
                            best = total;
                            bestFrom = previous;
                        }
                    }

                    newTotals[lag] = best + scores[i][lag];
                    from[lag] = bestFrom;
                }

                totals = newTotals;
                cameFrom.Add(from);
            }

            int[] path = new int[scores.Count];

            path[^1] = Array.IndexOf(totals, totals.Max());

            for (int i = path.Length - 1; i > 0; i--)
                path[i - 1] = cameFrom[i - 1][path[i]];

            return path;
        }

        // Least squares, with less weight to the points far off it (Huber)
        static void FitLine(List<FinePoint> points, out double offset, out double scale)
        {
            const double FullWeightSeconds = 0.005;
            const int Passes = 20;

            offset = 0;
            scale = 1;

            double[] weights = new double[points.Count];
            Array.Fill(weights, 1);

            for (int pass = 0; pass < Passes; pass++)
            {
                double totalWeight = weights.Sum();

                double meanMain = 0;
                double meanOther = 0;

                for (int i = 0; i < points.Count; i++)
                {
                    meanMain += (weights[i] * points[i].MainTime) / totalWeight;
                    meanOther += (weights[i] * points[i].OtherTime) / totalWeight;
                }

                double covariance = 0;
                double variance = 0;

                for (int i = 0; i < points.Count; i++)
                {
                    double main = points[i].MainTime - meanMain;

                    covariance += weights[i] * main * (points[i].OtherTime - meanOther);
                    variance += weights[i] * main * main;
                }

                scale = (variance > 0) ? (covariance / variance) : 1;
                offset = meanOther - (scale * meanMain);

                for (int i = 0; i < points.Count; i++)
                {
                    double deviation = Math.Abs(points[i].OtherTime - offset - (scale * points[i].MainTime));

                    weights[i] = (deviation <= FullWeightSeconds) ? 1 : (FullWeightSeconds / deviation);
                }
            }
        }

        // False if it's (nearly) silent
        bool LoadWindow(float[] audio, int start, float[] window)
        {
            Array.Clear(window);

            double sumSquares = 0;

            for (int i = 0; i < WindowSamples; i++)
            {
                float sample = audio[start + i];

                sumSquares += sample * sample;

                window[i] = sample * hann[i];
            }

            return Math.Sqrt(sumSquares / WindowSamples) >= MinWindowRms;
        }

        // The spectrum of the correlation of two signals, given theirs, with only the phase kept: its inverse peaks at the lag of b
        // behind a. Unscaled, as only how much peaks stand out matters.
        static void PhaseCorrelate(SpectrumBin<float>[] a, SpectrumBin<float>[] b, SpectrumBin<float>[] result)
        {
            int size = (a.Length - 1) * 2;

            int first = (int)Math.Ceiling((MinFrequency * size) / SampleRate);
            int last = (int)((MaxFrequency * size) / SampleRate);

            Array.Clear(result);

            for (int i = first; i <= last; i++)
            {
                float real = (a[i].Real * b[i].Real) + (a[i].Imaginary * b[i].Imaginary);
                float imaginary = (a[i].Real * b[i].Imaginary) - (a[i].Imaginary * b[i].Real);

                float magnitude = MathF.Sqrt((real * real) + (imaginary * imaginary));

                if (magnitude > 0)
                    result[i] = new SpectrumBin<float>(real / magnitude, imaginary / magnitude);
            }
        }

        // Cubic (Catmull-Rom), with silence outside the audio
        static float Interpolate(float[] audio, double position)
        {
            int index = (int)Math.Floor(position);

            if ((index < 1) || (index >= (audio.Length - 2)))
                return 0;

            float fraction = (float)(position - index);

            float a = audio[index - 1];
            float b = audio[index];
            float c = audio[index + 1];
            float d = audio[index + 2];

            return b + (0.5f * fraction * (c - a + (fraction * ((2 * a) - (5 * b) + (4 * c) - d + (fraction * ((3 * (b - c)) + d - a))))));
        }
    }
}
