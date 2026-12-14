using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkeuoPlayer
{
    public enum AudioEffectMode
    {
        None = 0,
        Vinyl = 1,
        LosslessRestore = 2
    }

    public sealed class AudioEffectSettingsSnapshot
    {
        public AudioEffectMode Mode { get; init; } = AudioEffectMode.None;
        public bool LosslessRestoreOnlyLossy { get; init; } = true;
        public bool VinylSurfaceNoiseEnabled { get; init; } = true;
        public float VinylDrive { get; init; } = 0.22f;
        public float VinylCrosstalk { get; init; } = 0.085f;
        public float VinylNoiseLevel { get; init; } = 0.0018f;
        public float RestoreIntensity { get; init; } = 0.55f;

        public AudioEffectSettingsSnapshot Clone() => new AudioEffectSettingsSnapshot
        {
            Mode = Mode,
            LosslessRestoreOnlyLossy = LosslessRestoreOnlyLossy,
            VinylSurfaceNoiseEnabled = VinylSurfaceNoiseEnabled,
            VinylDrive = VinylDrive,
            VinylCrosstalk = VinylCrosstalk,
            VinylNoiseLevel = VinylNoiseLevel,
            RestoreIntensity = RestoreIntensity
        };
    }

    public sealed class MutualAudioEffectCoordinator
    {
        private readonly object _gate = new object();
        private AudioEffectSettingsSnapshot _snapshot = new AudioEffectSettingsSnapshot();
        private string _currentExtension = string.Empty;

        public event Action<AudioEffectMode> ModeChanged;

        public AudioEffectMode CurrentMode
        {
            get { lock (_gate) return _snapshot.Mode; }
        }

        public bool IsVinylEnabled
        {
            get { lock (_gate) return _snapshot.Mode == AudioEffectMode.Vinyl; }
        }

        public bool IsLosslessRestoreEnabled
        {
            get { lock (_gate) return _snapshot.Mode == AudioEffectMode.LosslessRestore; }
        }

        public bool LosslessRestoreOnlyLossy
        {
            get { lock (_gate) return _snapshot.LosslessRestoreOnlyLossy; }
            set
            {
                lock (_gate)
                {
                    _snapshot = new AudioEffectSettingsSnapshot
                    {
                        Mode = _snapshot.Mode,
                        LosslessRestoreOnlyLossy = value,
                        VinylSurfaceNoiseEnabled = _snapshot.VinylSurfaceNoiseEnabled,
                        VinylDrive = _snapshot.VinylDrive,
                        VinylCrosstalk = _snapshot.VinylCrosstalk,
                        VinylNoiseLevel = _snapshot.VinylNoiseLevel,
                        RestoreIntensity = _snapshot.RestoreIntensity
                    };
                }
            }
        }

        public bool VinylSurfaceNoiseEnabled
        {
            get { lock (_gate) return _snapshot.VinylSurfaceNoiseEnabled; }
            set
            {
                lock (_gate)
                {
                    _snapshot = new AudioEffectSettingsSnapshot
                    {
                        Mode = _snapshot.Mode,
                        LosslessRestoreOnlyLossy = _snapshot.LosslessRestoreOnlyLossy,
                        VinylSurfaceNoiseEnabled = value,
                        VinylDrive = _snapshot.VinylDrive,
                        VinylCrosstalk = _snapshot.VinylCrosstalk,
                        VinylNoiseLevel = _snapshot.VinylNoiseLevel,
                        RestoreIntensity = _snapshot.RestoreIntensity
                    };
                }
            }
        }

        public void SetCurrentTrackExtension(string filePath)
        {
            string ext = string.IsNullOrWhiteSpace(filePath)
                ? string.Empty
                : Path.GetExtension(filePath).ToLowerInvariant();
            lock (_gate)
            {
                _currentExtension = ext;
            }
        }

        public AudioEffectMode SetEffectMode(AudioEffectMode mode)
        {
            AudioEffectMode nextMode = Enum.IsDefined(typeof(AudioEffectMode), mode) ? mode : AudioEffectMode.None;
            bool changed = false;

            lock (_gate)
            {
                if (nextMode != _snapshot.Mode)
                {
                    _snapshot = CloneWithMode(_snapshot, nextMode);
                    changed = true;
                }
            }

            if (changed)
                ModeChanged?.Invoke(nextMode);
            return nextMode;
        }

        public AudioEffectMode SetVinylEnabled(bool enabled)
        {
            AudioEffectMode nextMode;
            bool changed = false;

            lock (_gate)
            {
                nextMode = enabled
                    ? AudioEffectMode.Vinyl
                    : (_snapshot.Mode == AudioEffectMode.Vinyl ? AudioEffectMode.None : _snapshot.Mode);

                if (nextMode != _snapshot.Mode)
                {
                    _snapshot = CloneWithMode(_snapshot, nextMode);
                    changed = true;
                }
            }

            if (changed)
                ModeChanged?.Invoke(nextMode);
            return nextMode;
        }

        public AudioEffectMode ToggleVinyl() => SetVinylEnabled(!IsVinylEnabled);

        public AudioEffectMode SetLosslessRestoreEnabled(bool enabled)
        {
            AudioEffectMode nextMode;
            bool changed = false;

            lock (_gate)
            {
                nextMode = enabled
                    ? AudioEffectMode.LosslessRestore
                    : (_snapshot.Mode == AudioEffectMode.LosslessRestore ? AudioEffectMode.None : _snapshot.Mode);

                if (nextMode != _snapshot.Mode)
                {
                    _snapshot = CloneWithMode(_snapshot, nextMode);
                    changed = true;
                }
            }

            if (changed)
                ModeChanged?.Invoke(nextMode);
            return nextMode;
        }

        public AudioEffectMode ToggleLosslessRestore() => SetLosslessRestoreEnabled(!IsLosslessRestoreEnabled);

        public AudioEffectMode DisableAll() => SetEffectMode(AudioEffectMode.None);

        public AudioEffectSettingsSnapshot ReadSnapshot(out string ext)
        {
            lock (_gate)
            {
                ext = _currentExtension;
                return _snapshot.Clone();
            }
        }

        private static AudioEffectSettingsSnapshot CloneWithMode(AudioEffectSettingsSnapshot src, AudioEffectMode mode)
        {
            return new AudioEffectSettingsSnapshot
            {
                Mode = mode,
                LosslessRestoreOnlyLossy = src.LosslessRestoreOnlyLossy,
                VinylSurfaceNoiseEnabled = src.VinylSurfaceNoiseEnabled,
                VinylDrive = src.VinylDrive,
                VinylCrosstalk = src.VinylCrosstalk,
                VinylNoiseLevel = src.VinylNoiseLevel,
                RestoreIntensity = src.RestoreIntensity
            };
        }
    }

    public sealed class VinylEffectProcessor
    {
        private int _sampleRate;
        private int _channels;

        private double _resX1L, _resX2L, _resY1L, _resY2L;
        private double _resX1R, _resX2R, _resY1R, _resY2R;
        private double _b0, _b1, _b2, _a1, _a2;

        private double _wowPhase;
        private double _wowInc;

        private double _pinkB0, _pinkB1, _pinkB2;
        private uint _rngState = 0x5A17C39Du;

        public void Configure(int sampleRate, int channels)
        {
            sampleRate = Math.Max(8000, sampleRate);
            channels = Math.Max(1, channels);
            if (_sampleRate == sampleRate && _channels == channels) return;

            _sampleRate = sampleRate;
            _channels = channels;
            RecalculateCoefficients(sampleRate);
            ResetState();
        }

        public void ResetState()
        {
            _resX1L = _resX2L = _resY1L = _resY2L = 0.0;
            _resX1R = _resX2R = _resY1R = _resY2R = 0.0;
            _pinkB0 = _pinkB1 = _pinkB2 = 0.0;
            _wowPhase = 0.0;
        }

        private void RecalculateCoefficients(int fs)
        {
            double fc = Math.Min(42.0, fs * 0.015);
            double q = 1.35;
            double omega = 2.0 * Math.PI * fc / fs;
            double sinW = Math.Sin(omega);
            double cosW = Math.Cos(omega);
            double alpha = sinW / (2.0 * q);

            double a0 = 1.0 + alpha;
            _b0 = (alpha * 0.45) / a0;
            _b1 = 0.0;
            _b2 = (-alpha * 0.45) / a0;
            _a1 = (-2.0 * cosW) / a0;
            _a2 = (1.0 - alpha) / a0;

            _wowInc = (2.0 * Math.PI * 0.65) / fs;
        }

        public void ProcessInPlace(short[] pcm, int sampleCount, AudioEffectSettingsSnapshot cfg, float mix)
        {
            if (pcm == null || sampleCount <= 0 || mix <= 0.0001f) return;
            int ch = Math.Max(1, _channels);
            int frames = sampleCount / ch;
            if (frames <= 0) return;

            double drive = Math.Max(0.0, Math.Min(0.65, cfg.VinylDrive));
            double crosstalk = Math.Max(0.0, Math.Min(0.25, cfg.VinylCrosstalk));
            double noiseAmp = cfg.VinylSurfaceNoiseEnabled ? Math.Max(0.0, Math.Min(0.008, cfg.VinylNoiseLevel)) : 0.0;
            double wet = Math.Max(0.0, Math.Min(1.0, mix));
            double dry = 1.0 - wet;

            if (ch >= 2)
            {
                for (int f = 0; f < frames; f++)
                {
                    int idx = f * ch;
                    double inL = pcm[idx] / 32768.0;
                    double inR = pcm[idx + 1] / 32768.0;

                    _wowPhase += _wowInc;
                    if (_wowPhase > Math.PI * 2.0) _wowPhase -= Math.PI * 2.0;
                    double subtleBias = 0.004 * Math.Sin(_wowPhase);

                    double resL = _b0 * inL + _b1 * _resX1L + _b2 * _resX2L - _a1 * _resY1L - _a2 * _resY2L;
                    _resX2L = _resX1L; _resX1L = inL; _resY2L = _resY1L; _resY1L = resL;

                    double resR = _b0 * inR + _b1 * _resX1R + _b2 * _resX2R - _a1 * _resY1R - _a2 * _resY2R;
                    _resX2R = _resX1R; _resX1R = inR; _resY2R = _resY1R; _resY1R = resR;

                    double xl = inL + subtleBias + resL * 0.25;
                    double xr = inR + subtleBias + resR * 0.25;
                    double warmL = xl + drive * (xl * xl * 0.35);
                    double warmR = xr + drive * (xr * xr * 0.35);

                    double crossL = (1.0 - crosstalk) * warmL + crosstalk * warmR;
                    double crossR = (1.0 - crosstalk) * warmR + crosstalk * warmL;

                    double nL = 0.0, nR = 0.0;
                    if (noiseAmp > 0.0)
                    {
                        nL = NextSoftSurfaceNoise() * noiseAmp;
                        nR = NextSoftSurfaceNoise() * noiseAmp;
                    }

                    double outL = dry * inL + wet * (crossL + nL);
                    double outR = dry * inR + wet * (crossR + nR);

                    pcm[idx] = ClampToShort(outL * 32768.0);
                    pcm[idx + 1] = ClampToShort(outR * 32768.0);

                    for (int c = 2; c < ch; c++)
                    {
                        double inC = pcm[idx + c] / 32768.0;
                        double outC = dry * inC + wet * (inC + drive * 0.12 * inC * inC);
                        pcm[idx + c] = ClampToShort(outC * 32768.0);
                    }
                }
            }
            else
            {
                for (int f = 0; f < frames; f++)
                {
                    double inM = pcm[f] / 32768.0;
                    _wowPhase += _wowInc;
                    if (_wowPhase > Math.PI * 2.0) _wowPhase -= Math.PI * 2.0;

                    double resM = _b0 * inM + _b1 * _resX1L + _b2 * _resX2L - _a1 * _resY1L - _a2 * _resY2L;
                    _resX2L = _resX1L; _resX1L = inM; _resY2L = _resY1L; _resY1L = resM;

                    double xm = inM + 0.003 * Math.Sin(_wowPhase) + resM * 0.25;
                    double warmM = xm + drive * (xm * xm * 0.35);
                    double nM = noiseAmp > 0.0 ? NextSoftSurfaceNoise() * noiseAmp : 0.0;
                    double outM = dry * inM + wet * (warmM + nM);

                    pcm[f] = ClampToShort(outM * 32768.0);
                }
            }
        }

        private double NextSoftSurfaceNoise()
        {
            _rngState ^= _rngState << 13;
            _rngState ^= _rngState >> 17;
            _rngState ^= _rngState << 5;
            double white = ((_rngState & 0xFFFFFF) / 8388608.0) - 1.0;

            _pinkB0 = 0.99765 * _pinkB0 + white * 0.0990460;
            _pinkB1 = 0.96300 * _pinkB1 + white * 0.2965164;
            _pinkB2 = 0.57000 * _pinkB2 + white * 1.0526913;
            return (_pinkB0 + _pinkB1 + _pinkB2 + white * 0.1848) * 0.22;
        }

        private static short ClampToShort(double v)
        {
            if (v > 32767.0) return 32767;
            if (v < -32768.0) return -32768;
            return (short)Math.Round(v);
        }
    }

    public sealed class LosslessRestoreProcessor
    {
        private static readonly string[] LossyExtensions = { ".mp3", ".aac", ".m4a", ".ogg", ".opus", ".wma" };

        private int _sampleRate;
        private int _channels;

        private double[] _lpState;
        private double[] _prevSample;
        private double _airAlpha;
        private double _rateScale;

        public void Configure(int sampleRate, int channels)
        {
            sampleRate = Math.Max(8000, sampleRate);
            channels = Math.Max(1, channels);
            if (_sampleRate == sampleRate && _channels == channels) return;

            _sampleRate = sampleRate;
            _channels = channels;
            _lpState = new double[channels];
            _prevSample = new double[channels];

            RecalculateBySampleRate(sampleRate);
            ResetState();
        }

        public void ResetState()
        {
            if (_lpState != null) Array.Clear(_lpState, 0, _lpState.Length);
            if (_prevSample != null) Array.Clear(_prevSample, 0, _prevSample.Length);
        }

        public static bool IsLossyExtension(string ext)
        {
            if (string.IsNullOrWhiteSpace(ext)) return false;
            string norm = ext.StartsWith(".") ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();
            for (int i = 0; i < LossyExtensions.Length; i++)
            {
                if (LossyExtensions[i] == norm) return true;
            }
            return false;
        }

        private void RecalculateBySampleRate(int fs)
        {
            double fc = Math.Min(7500.0, fs * 0.34);
            double dt = 1.0 / fs;
            double rc = 1.0 / (2.0 * Math.PI * Math.Max(500.0, fc));
            _airAlpha = dt / (rc + dt);

            if (fs <= 44100) _rateScale = 1.05;
            else if (fs <= 48000) _rateScale = 0.92;
            else _rateScale = 0.72;
        }

        public void ProcessInPlace(short[] pcm, int sampleCount, string extension, AudioEffectSettingsSnapshot cfg, float mix)
        {
            if (pcm == null || sampleCount <= 0 || mix <= 0.0001f) return;
            if (cfg.LosslessRestoreOnlyLossy && !IsLossyExtension(extension)) return;

            int ch = Math.Max(1, _channels);
            int frames = sampleCount / ch;
            if (frames <= 0) return;

            double intensity = Math.Max(0.0, Math.Min(1.0, cfg.RestoreIntensity)) * _rateScale;
            double wet = Math.Max(0.0, Math.Min(1.0, mix));
            double dry = 1.0 - wet;

            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * ch;
                for (int c = 0; c < ch; c++)
                {
                    int idx = baseIdx + c;
                    double x = pcm[idx] / 32768.0;

                    _lpState[c] += _airAlpha * (x - _lpState[c]);
                    double airBand = x - _lpState[c];

                    double delta = x - _prevSample[c];
                    _prevSample[c] = x;
                    double transientBoost = Math.Tanh(delta * 4.5) * 0.14 * intensity;

                    double harmonicOver = Math.Tanh(airBand * 3.0) * 0.22 * intensity;
                    double restored = x + (airBand * 0.55 * intensity) + harmonicOver + transientBoost;

                    if (Math.Abs(restored) > 0.88)
                    {
                        double sign = restored >= 0 ? 1.0 : -1.0;
                        double over = Math.Abs(restored) - 0.88;
                        restored = sign * (0.88 + 0.12 * Math.Tanh(over * 6.0));
                    }

                    double outSample = dry * x + wet * restored;
                    pcm[idx] = ClampToShort(outSample * 32768.0);
                }
            }
        }

        private static short ClampToShort(double v)
        {
            if (v > 32767.0) return 32767;
            if (v < -32768.0) return -32768;
            return (short)Math.Round(v);
        }
    }

    public sealed class AudioEffectPipeline
    {
        private readonly MutualAudioEffectCoordinator _coordinator;
        private readonly VinylEffectProcessor _vinyl = new VinylEffectProcessor();
        private readonly LosslessRestoreProcessor _restore = new LosslessRestoreProcessor();

        private AudioEffectMode _lastActiveMode = AudioEffectMode.None;
        private float _vinylMix;
        private float _restoreMix;

        public AudioEffectPipeline(MutualAudioEffectCoordinator coordinator)
        {
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        }

        public void Reset()
        {
            _vinyl.ResetState();
            _restore.ResetState();
            _lastActiveMode = AudioEffectMode.None;
            _vinylMix = 0f;
            _restoreMix = 0f;
        }

        public void ProcessPcmChunk(short[] pcm, int sampleCount, int sampleRate, int channels)
        {
            if (pcm == null || sampleCount <= 0) return;

            _vinyl.Configure(sampleRate, channels);
            _restore.Configure(sampleRate, channels);

            AudioEffectSettingsSnapshot snap = _coordinator.ReadSnapshot(out string ext);
            AudioEffectMode targetMode = snap.Mode;

            if (targetMode != _lastActiveMode)
            {
                if (targetMode == AudioEffectMode.Vinyl)
                    _vinyl.ResetState();
                else if (targetMode == AudioEffectMode.LosslessRestore)
                    _restore.ResetState();
                _lastActiveMode = targetMode;
            }

            float step = Math.Max(0.04f, Math.Min(1.0f, (sampleCount / (float)Math.Max(1, channels)) / (Math.Max(8000, sampleRate) * 0.012f)));

            float targetVinyl = targetMode == AudioEffectMode.Vinyl ? 1f : 0f;
            float targetRestore = targetMode == AudioEffectMode.LosslessRestore ? 1f : 0f;

            _vinylMix = MoveTowards(_vinylMix, targetVinyl, step);
            _restoreMix = MoveTowards(_restoreMix, targetRestore, step);

            if (_vinylMix > 0.0001f)
                _vinyl.ProcessInPlace(pcm, sampleCount, snap, _vinylMix);

            if (_restoreMix > 0.0001f)
                _restore.ProcessInPlace(pcm, sampleCount, ext, snap, _restoreMix);
        }

        private static float MoveTowards(float cur, float target, float maxDelta)
        {
            if (Math.Abs(target - cur) <= maxDelta) return target;
            return cur + Math.Sign(target - cur) * maxDelta;
        }
    }

    internal static class ColorUtil
    {
        public static Color Blend(Color a, Color b, float t)
        {
            if (float.IsNaN(t)) t = 0f;
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                ClampByte(a.A + (b.A - a.A) * t),
                ClampByte(a.R + (b.R - a.R) * t),
                ClampByte(a.G + (b.G - a.G) * t),
                ClampByte(a.B + (b.B - a.B) * t));
        }

        private static int ClampByte(float v) => Math.Max(0, Math.Min(255, (int)Math.Round(v)));

        public static Color Lighten(Color c, float t) => Blend(c, Color.White, t);
        public static Color Darken(Color c, float t) => Blend(c, Color.Black, t);

        public static void RgbToHsv(Color c, out float h, out float s, out float v)
        {
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b));
            float min = Math.Min(r, Math.Min(g, b));
            float d = max - min;
            v = max;
            s = max <= 0.0001f ? 0f : d / max;
            if (d <= 0.0001f) { h = 0f; return; }

            if (max == r) h = 60f * (((g - b) / d) % 6f);
            else if (max == g) h = 60f * (((b - r) / d) + 2f);
            else h = 60f * (((r - g) / d) + 4f);

            if (h < 0f) h += 360f;
        }

        public static Color HsvToRgb(float h, float s, float v)
        {
            h = ((h % 360f) + 360f) % 360f;
            s = Math.Max(0f, Math.Min(1f, s));
            v = Math.Max(0f, Math.Min(1f, v));

            float c = v * s;
            float x = c * (1f - Math.Abs((h / 60f) % 2f - 1f));
            float m = v - c;
            float r, g, b;

            if (h < 60f) { r = c; g = x; b = 0f; }
            else if (h < 120f) { r = x; g = c; b = 0f; }
            else if (h < 180f) { r = 0f; g = c; b = x; }
            else if (h < 240f) { r = 0f; g = x; b = c; }
            else if (h < 300f) { r = x; g = 0f; b = c; }
            else { r = c; g = 0f; b = x; }

            return Color.FromArgb(
                ClampByte((r + m) * 255f),
                ClampByte((g + m) * 255f),
                ClampByte((b + m) * 255f));
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float w = Math.Max(0.5f, r.Width);
            float h = Math.Max(0.5f, r.Height);
            var safeRect = new RectangleF(r.X, r.Y, w, h);

            float d = Math.Min(radius * 2f, Math.Min(w, h));
            if (d <= 0.5f)
            {
                path.AddRectangle(safeRect);
                return path;
            }

            path.AddArc(safeRect.X, safeRect.Y, d, d, 180, 90);
            path.AddArc(safeRect.Right - d, safeRect.Y, d, d, 270, 90);
            path.AddArc(safeRect.Right - d, safeRect.Bottom - d, d, d, 0, 90);
            path.AddArc(safeRect.X, safeRect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public enum AppLanguage { ZhCn, EnUs, JaJp }

    internal static class I18n
    {
        public static AppLanguage Current { get; set; } = AppLanguage.ZhCn;

        public static string CycleLanguageLabel()
        {
            switch (Current)
            {
                case AppLanguage.ZhCn: return "中";
                case AppLanguage.EnUs: return "EN";
                default: return "JA";
            }
        }

        public static string AppTitle()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Skeuo Player — Walkman";
                case AppLanguage.JaJp: return "Skeuo Player — Walkman";
                default: return "Skeuo Player — Walkman";
            }
        }

        public static string UnknownArtist()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Unknown Artist";
                case AppLanguage.JaJp: return "不明なアーティスト";
                default: return "未知艺术家";
            }
        }

        public static string LanguageTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Language: English (Switch)";
                case AppLanguage.JaJp: return "言語: 日本語（切替）";
                default: return "语言：简体中文（切换）";
            }
        }

        public static string OpenFolderTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Open Music Folder";
                case AppLanguage.JaJp: return "音楽フォルダを開く";
                default: return "打开音乐文件夹";
            }
        }

        public static string PickImageTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Extract Theme Color from Image";
                case AppLanguage.JaJp: return "画像からテーマカラーを抽出";
                default: return "从图片提取主题色";
            }
        }

        public static string AutoColorTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Auto Accent from Cover Art";
                case AppLanguage.JaJp: return "ジャケットから自動配色";
                default: return "自动跟随专辑封面取色（开/关）";
            }
        }

        public static string ThemeTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Toggle Dark / Light Theme";
                case AppLanguage.JaJp: return "ダーク / ライトテーマ切替";
                default: return "切换深色 / 浅色主题";
            }
        }

        public static string CassetteModeTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Cassette Reel Mode";
                case AppLanguage.JaJp: return "カセットリールモード";
                default: return "磁带模式（双滚轮旋转动画）";
            }
        }

        public static string ThemeModeName(PlayerThemeMode mode)
        {
            switch (mode)
            {
                case PlayerThemeMode.Cassette:
                    return Current == AppLanguage.EnUs ? "Cassette Deck"
                         : Current == AppLanguage.JaJp  ? "カセットデッキ" : "磁带机";
                case PlayerThemeMode.Cd:
                    return Current == AppLanguage.EnUs ? "Portable CD"
                         : Current == AppLanguage.JaJp  ? "CDプレーヤー" : "CD 机";
                case PlayerThemeMode.Vinyl:
                    return Current == AppLanguage.EnUs ? "Turntable"
                         : Current == AppLanguage.JaJp  ? "レコード" : "黑胶唱机";
                default:
                    return Current == AppLanguage.EnUs ? "Default"
                         : Current == AppLanguage.JaJp  ? "デフォルト" : "默认播放器";
            }
        }

        public static string ThemeModeTooltip(PlayerThemeMode mode)
        {
            string suffix = Current == AppLanguage.EnUs ? " (click to switch)"
                          : Current == AppLanguage.JaJp  ? "（クリックで切替）" : "（点击切换舞台）";
            return ThemeModeName(mode) + suffix;
        }

        public static string PlaylistDrawerTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Toggle Queue Drawer";
                case AppLanguage.JaJp: return "再生キューを開閉";
                default: return "展开 / 收起播放队列";
            }
        }

        public static string DrawerTitle()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "PLAYLIST QUEUE";
                case AppLanguage.JaJp: return "再生キュー";
                default: return "播放队列";
            }
        }

        public static string ModeTooltip(PlayMode mode)
        {
            switch (Current)
            {
                case AppLanguage.EnUs:
                    return mode == PlayMode.RepeatOne ? "Mode: Repeat One"
                         : mode == PlayMode.Shuffle   ? "Mode: Shuffle"
                         : "Mode: Repeat All";
                case AppLanguage.JaJp:
                    return mode == PlayMode.RepeatOne ? "再生モード：1曲リピート"
                         : mode == PlayMode.Shuffle   ? "再生モード：シャッフル"
                         : "再生モード：全曲リピート";
                default:
                    return mode == PlayMode.RepeatOne ? "播放模式：单曲循环"
                         : mode == PlayMode.Shuffle   ? "播放模式：随机播放"
                         : "播放模式：列表循环";
            }
        }

        public static string FavTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Favorite / Unfavorite Track";
                case AppLanguage.JaJp: return "お気に入り登録 / 解除";
                default: return "收藏 / 取消收藏当前曲目";
            }
        }

        public static string VolumeTooltip()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Volume";
                case AppLanguage.JaJp: return "音量";
                default: return "音量调节";
            }
        }

        public static string VinylEffectTooltip(bool enabled)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return enabled ? "Vinyl Effect: ON (Mutually Exclusive)" : "Vinyl Effect: OFF";
                case AppLanguage.JaJp: return enabled ? "レコード効果：オン（排他）" : "レコード効果：オフ";
                default: return enabled ? "黑胶音效：已开启（与无损还原互斥）" : "黑胶音效：已关闭";
            }
        }

        public static string LosslessRestoreTooltip(bool enabled)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return enabled ? "Lossless Restore: ON (Mutually Exclusive)" : "Lossless Restore: OFF";
                case AppLanguage.JaJp: return enabled ? "ロスレス復元：オン（排他）" : "ロスレス復元：オフ";
                default: return enabled ? "无损还原：已开启（与黑胶音效互斥）" : "无损还原：已关闭";
            }
        }

        public static string GlassTooltip(bool enabled)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return enabled ? "Liquid Glass: ON" : "Liquid Glass: OFF";
                case AppLanguage.JaJp: return enabled ? "リキッドガラス：オン" : "リキッドガラス：オフ";
                default: return enabled ? "液态玻璃：已开启" : "液态玻璃：已关闭";
            }
        }

        public static string EffectChangedStatus(AudioEffectMode mode)
        {
            switch (Current)
            {
                case AppLanguage.EnUs:
                    return mode == AudioEffectMode.Vinyl ? "Switched to Vinyl Effect"
                         : mode == AudioEffectMode.LosslessRestore ? "Switched to Lossless Restore"
                         : "Audio effects bypassed";
                case AppLanguage.JaJp:
                    return mode == AudioEffectMode.Vinyl ? "レコード効果に切替えました"
                         : mode == AudioEffectMode.LosslessRestore ? "ロスレス復元に切替えました"
                         : "エフェクトをオフにしました";
                default:
                    return mode == AudioEffectMode.Vinyl ? "已切换至黑胶音效"
                         : mode == AudioEffectMode.LosslessRestore ? "已切换至无损还原"
                         : "已关闭音效处理（直通）";
            }
        }

        public static string FolderDialogDescription()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Select a folder with music files (MP3 / FLAC / WAV / M4A / AAC)";
                case AppLanguage.JaJp: return "音楽フォルダを選択してください（MP3 / FLAC / WAV / M4A / AAC）";
                default: return "选择包含音乐文件的目录（支持 MP3 / FLAC / WAV / M4A / AAC）";
            }
        }

        public static string ScanningStatus()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Scanning folder...";
                case AppLanguage.JaJp: return "フォルダをスキャン中...";
                default: return "正在扫描目录...";
            }
        }

        public static string ScanningWindowTitle(int count)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return $"Skeuo Player — Scanned {count} tracks...";
                case AppLanguage.JaJp: return $"Skeuo Player — {count} 曲をスキャン済み...";
                default: return $"Skeuo Player — 已扫描 {count} 首曲目...";
            }
        }

        public static string ScanningProgressStatus(int count)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return $"Scanning folder... {count} tracks found";
                case AppLanguage.JaJp: return $"フォルダをスキャン中... {count} 曲検出";
                default: return $"正在扫描目录... 已发现 {count} 首曲目";
            }
        }

        public static string ScanFailedTitle()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Error";
                case AppLanguage.JaJp: return "エラー";
                default: return "错误";
            }
        }

        public static string ScanFailedMsg(string detail)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Scan failed: " + detail;
                case AppLanguage.JaJp: return "スキャンに失敗しました: " + detail;
                default: return "扫描失败：" + detail;
            }
        }

        public static string NoSupportedFilesStatus()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "No supported audio files found";
                case AppLanguage.JaJp: return "対応する音声ファイルが見つかりません";
                default: return "未找到受支持的音频文件";
            }
        }

        public static string NoSupportedFilesMsg()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "No supported audio files found in this folder.";
                case AppLanguage.JaJp: return "このフォルダには対応する音声ファイルがありません。";
                default: return "该目录下没有找到受支持的音频文件。";
            }
        }

        public static string InfoTitle()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Info";
                case AppLanguage.JaJp: return "案内";
                default: return "提示";
            }
        }

        public static string LoadedTracksStatus(int count)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return $"Loaded {count} tracks · Double-click to play";
                case AppLanguage.JaJp: return $"{count} 曲を読み込みました · ダブルクリックで再生";
                default: return $"已加载 {count} 首曲目 · 双击播放";
            }
        }

        public static string PickImageTitle()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Select an image to extract theme color";
                case AppLanguage.JaJp: return "テーマカラー抽出用の画像を選択";
                default: return "选择用于提取主题色的图片";
            }
        }

        public static string ImageFilter()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif|All Files|*.*";
                case AppLanguage.JaJp: return "画像ファイル|*.jpg;*.jpeg;*.png;*.bmp;*.gif|すべてのファイル|*.*";
                default: return "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif|所有文件|*.*";
            }
        }

        public static string ImageLoadFailedMsg(string detail)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Failed to load image: " + detail;
                case AppLanguage.JaJp: return "画像の読み込みに失敗しました: " + detail;
                default: return "图片加载失败：" + detail;
            }
        }

        public static string EmptyStageHint()
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Click top-left folder to load tracks";
                case AppLanguage.JaJp: return "左上のフォルダから曲を読み込み";
                default: return "点击左上角文件夹加载曲目";
            }
        }

        public static string DecodingStatus(string title)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Decoding & analyzing loudness: " + title + " ...";
                case AppLanguage.JaJp: return "デコードと音量解析中: " + title + " ...";
                default: return "正在解码并分析响度：" + title + " ...";
            }
        }

        public static string PlayingStatus(string title, string ext, int rate, int bits, int ch, float gain, bool hiRes)
        {
            switch (Current)
            {
                case AppLanguage.EnUs:
                    return $"Playing: {title}  [{ext} | {rate}Hz {bits}bit {ch}ch | Gain {gain:F2}x]{(hiRes ? " [Sony Hi-Res]" : string.Empty)}";
                case AppLanguage.JaJp:
                    return $"再生中: {title}  [{ext} | {rate}Hz {bits}bit {ch}ch | ゲイン {gain:F2}x]{(hiRes ? " [Sony Hi-Res]" : string.Empty)}";
                default:
                    return $"正在播放：{title}  [{ext} | {rate}Hz {bits}bit {ch}ch | 增益 {gain:F2}x]{(hiRes ? " [Sony Hi-Res 小金标]" : string.Empty)}";
            }
        }

        public static string PlayFailed(string detail)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Playback failed: " + detail;
                case AppLanguage.JaJp: return "再生に失敗しました: " + detail;
                default: return "播放失败：" + detail;
            }
        }

        public static string SeekFailed(string detail)
        {
            switch (Current)
            {
                case AppLanguage.EnUs: return "Seek failed: " + detail;
                case AppLanguage.JaJp: return "シークに失敗しました: " + detail;
                default: return "跳转失败：" + detail;
            }
        }
    }

    public sealed class AppSettings
    {
        public bool IsDark { get; set; } = true;
        public bool AutoCoverAccent { get; set; } = false;
        public float Volume { get; set; } = 0.85f;
        public PlayMode Mode { get; set; } = PlayMode.RepeatAll;
        public bool CassetteMode { get; set; } = false;
        public string ThemeMode { get; set; } = "Default";
        public bool GlassEnabled { get; set; } = false;
        public AudioEffectMode EffectMode { get; set; } = AudioEffectMode.None;
        public string LastFolder { get; set; } = string.Empty;
        public AppLanguage Language { get; set; } = AppLanguage.ZhCn;
        public List<string> Favorites { get; } = new List<string>();

        private static string GetSettingsFilePath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "SkeuoPlayer", "settings.txt");
        }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            string path = GetSettingsFilePath();
            if (!File.Exists(path)) return s;

            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
                var favSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (string rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1);

                    switch (key)
                    {
                        case "IsDark":
                            if (bool.TryParse(val, out bool bDark)) s.IsDark = bDark;
                            break;
                        case "AutoCoverAccent":
                            if (bool.TryParse(val, out bool bAuto)) s.AutoCoverAccent = bAuto;
                            break;
                        case "Volume":
                            if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float vol))
                                s.Volume = Math.Max(0f, Math.Min(1f, vol));
                            break;
                        case "Mode":
                            if (Enum.TryParse(val, true, out PlayMode pm)) s.Mode = pm;
                            break;
                        case "CassetteMode":
                            if (bool.TryParse(val, out bool bCass)) s.CassetteMode = bCass;
                            break;
                        case "ThemeMode":
                            if (Enum.TryParse(val, true, out PlayerThemeMode tm)) s.ThemeMode = tm.ToString();
                            break;
                        case "GlassEnabled":
                            if (bool.TryParse(val, out bool bGlass)) s.GlassEnabled = bGlass;
                            break;
                        case "EffectMode":
                            if (Enum.TryParse(val, true, out AudioEffectMode em)) s.EffectMode = em;
                            break;
                        case "LastFolder":
                            s.LastFolder = val;
                            break;
                        case "Language":
                            if (Enum.TryParse(val, true, out AppLanguage lang)) s.Language = lang;
                            break;
                        case "Favorite":
                            string f = val.Trim();
                            if (f.Length > 0 && favSeen.Add(f))
                                s.Favorites.Add(f);
                            break;
                    }
                }
            }
            catch { }

            return s;
        }

        public void Save()
        {
            try
            {
                string path = GetSettingsFilePath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var sb = new StringBuilder();
                sb.Append("IsDark=").Append(IsDark ? "true" : "false").Append('\n');
                sb.Append("AutoCoverAccent=").Append(AutoCoverAccent ? "true" : "false").Append('\n');
                sb.Append("Volume=").Append(Volume.ToString("0.####", CultureInfo.InvariantCulture)).Append('\n');
                sb.Append("Mode=").Append(Mode.ToString()).Append('\n');
                sb.Append("CassetteMode=").Append(CassetteMode ? "true" : "false").Append('\n');
                sb.Append("ThemeMode=").Append(ThemeMode ?? "Default").Append('\n');
                sb.Append("GlassEnabled=").Append(GlassEnabled ? "true" : "false").Append('\n');
                sb.Append("EffectMode=").Append(EffectMode.ToString()).Append('\n');
                sb.Append("LastFolder=").Append(LastFolder ?? string.Empty).Append('\n');
                sb.Append("Language=").Append(Language.ToString()).Append('\n');

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string f in Favorites)
                {
                    if (string.IsNullOrWhiteSpace(f)) continue;
                    string trimmed = f.Trim();
                    if (seen.Add(trimmed))
                        sb.Append("Favorite=").Append(trimmed).Append('\n');
                }

                var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                File.WriteAllText(path, sb.ToString(), utf8Bom);
            }
            catch { }
        }
    }

    public class ThemePalette
    {
        public bool IsDark;
        public Color WindowBg, PanelBg, PanelLight, PanelDark;
        public Color TextPrimary, TextSecondary, TextMuted;
        public Color Accent, AccentSoft;
        public Color BorderColor, HighlightColor, ShadowColor;
        public Color ListSelectedBg, ProgressTrack;
    }

    public class ThemeEngine
    {
        private static readonly Color DefaultAccent = Color.FromArgb(0xF5, 0xF5, 0xF7);

        public ThemePalette Palette { get; private set; }
        public bool IsDark { get; private set; } = true;
        public bool AutoCoverAccent { get; set; } = false;
        public Color MonetAccent { get; private set; } = DefaultAccent;

        public event EventHandler ThemeChanged;

        public ThemeEngine() { Rebuild(); }

        public void SetDark(bool isDark)
        {
            if (IsDark == isDark) return;
            IsDark = isDark;
            Rebuild();
        }

        public void ToggleDark()
        {
            IsDark = !IsDark;
            Rebuild();
        }

        public void SetAccentFromImage(Image img)
        {
            MonetAccent = img == null ? DefaultAccent : ExtractAccent(img);
            Rebuild();
        }

        public void ResetAccent()
        {
            MonetAccent = DefaultAccent;
            Rebuild();
        }

        private void Rebuild()
        {
            Color acc = MonetAccent;
            var p = new ThemePalette { IsDark = IsDark };
            if (IsDark)
            {
                p.WindowBg       = Color.FromArgb(0, 0, 0);
                p.PanelBg        = Color.FromArgb(14, 14, 16);
                p.PanelLight     = Color.FromArgb(32, 32, 36);
                p.PanelDark      = Color.FromArgb(6, 6, 8);
                p.TextPrimary    = Color.FromArgb(245, 245, 247);
                p.TextSecondary  = Color.FromArgb(170, 173, 180);
                p.TextMuted      = Color.FromArgb(118, 122, 130);
                p.Accent         = acc;
                p.AccentSoft     = ColorUtil.Blend(Color.FromArgb(22, 22, 26), acc, 0.22f);
                p.BorderColor    = Color.FromArgb(44, 255, 255, 255);
                p.HighlightColor = Color.FromArgb(65, 255, 255, 255);
                p.ShadowColor    = Color.FromArgb(180, 0, 0, 0);
                p.ListSelectedBg = Color.FromArgb(30, 32, 38);
                p.ProgressTrack  = Color.FromArgb(72, 75, 82);
            }
            else
            {
                p.WindowBg       = ColorUtil.Blend(Color.FromArgb(245, 244, 240), acc, 0.04f);
                p.PanelBg        = ColorUtil.Blend(Color.FromArgb(255, 254, 251), acc, 0.05f);
                p.PanelLight     = Color.White;
                p.PanelDark      = ColorUtil.Darken(p.PanelBg, 0.12f);
                p.TextPrimary    = Color.FromArgb(26, 28, 34);
                p.TextSecondary  = Color.FromArgb(92, 96, 106);
                p.TextMuted      = Color.FromArgb(145, 149, 158);
                p.Accent         = ColorUtil.Darken(acc, 0.10f);
                p.AccentSoft     = ColorUtil.Blend(p.PanelBg, acc, 0.22f);
                p.BorderColor    = Color.FromArgb(42, 0, 0, 0);
                p.HighlightColor = Color.FromArgb(230, 255, 255, 255);
                p.ShadowColor    = Color.FromArgb(32, 0, 0, 0);
                p.ListSelectedBg = ColorUtil.Blend(p.PanelBg, acc, 0.24f);
                p.ProgressTrack  = Color.FromArgb(205, 208, 214);
            }
            Palette = p;
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        public static Color ExtractAccent(Image src)
        {
            const int N = 48;
            try
            {
                if (src == null) return DefaultAccent;
                using var bmp = new Bitmap(N, N, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode   = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, 0, 0, N, N);
                }

                double[] w = new double[36];
                double[] sSum = new double[36];
                double[] vSum = new double[36];

                for (int y = 0; y < N; y++)
                {
                    for (int x = 0; x < N; x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        ColorUtil.RgbToHsv(c, out float h, out float s, out float v);
                        if (s < 0.20f || v < 0.12f || v > 0.97f) continue;

                        int bin = Math.Max(0, Math.Min(35, (int)(h / 10f)));
                        double vw = 0.35 + 0.65 * (1.0 - Math.Abs(v - 0.58) * 1.15);
                        if (vw < 0) vw = 0;
                        double weight = s * s * vw;
                        if (weight <= 0.0005) continue;

                        w[bin] += weight;
                        sSum[bin] += s * weight;
                        vSum[bin] += v * weight;
                    }
                }

                int bestBin = -1;
                double bestW = 0;
                for (int i = 0; i < 36; i++)
                {
                    if (w[i] > bestW) { bestW = w[i]; bestBin = i; }
                }
                if (bestBin < 0) return DefaultAccent;

                float hue = (bestBin + 0.5f) * 10f;
                float sat = Math.Max(0.48f, Math.Min(0.92f, (float)(sSum[bestBin] / w[bestBin])));
                float val = Math.Max(0.50f, Math.Min(0.90f, (float)(vSum[bestBin] / w[bestBin])));
                return ColorUtil.HsvToRgb(hue, sat, val);
            }
            catch
            {
                return DefaultAccent;
            }
        }
    }

    public sealed class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                   | ControlStyles.SupportsTransparentBackColor, true);
        }
    }

    public enum SkeuoIcon
    {
        None, Prev, Play, Pause, Next, Folder, Palette, SunMoon,
        RepeatAll, RepeatOne, Shuffle, Volume, AutoColor, PlaylistDrawer, StarOutline, CassetteMode,
        VinylDisc, LosslessRestore, Glass
    }

    public enum TapeGrade
    {
        StandardJhf,
        CdUcx,
        HiResMetallic
    }

    /// <summary>舞台形态主题：默认播放器 / 磁带机 / 随身 CD 机 / 点唱机黑胶。</summary>
    public enum PlayerThemeMode
    {
        Default,
        Cassette,
        Cd,
        Vinyl
    }

    public struct CassetteLayoutInfo
    {
        public Rectangle Body;
        public Rectangle StickerRect;
        public Rectangle WhiteLabelRect;
        public Rectangle SilverLabelRect;
        public Rectangle NrBoxRect;
        public Rectangle MechRect;
        public Rectangle WindowRect;
        public PointF UpperReelCenter;
        public PointF LowerReelCenter;
        public float ReelHubRadius;
        public float MaxPackRadius;
    }

    public static class SkeuomorphicRenderer
    {
        private static Bitmap _noiseTex;

        private static Bitmap GetNoiseTexture()
        {
            if (_noiseTex != null) return _noiseTex;
            var bmp = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
            var rng = new Random(20261213);
            for (int y = 0; y < 96; y++)
            {
                for (int x = 0; x < 96; x++)
                {
                    int v = rng.Next(0, 255);
                    bmp.SetPixel(x, y, Color.FromArgb(9, v, v, v));
                }
            }
            _noiseTex = bmp;
            return _noiseTex;
        }

        // 无损容器扩展名（alac 裸扩展名；m4a 可能是 ALAC 也可能是 AAC，按保守口径归入有损，避免误升档）
        private static readonly HashSet<string> _losslessExt = new(StringComparer.OrdinalIgnoreCase)
        {
            ".flac", ".wav", ".aiff", ".aif", ".ape", ".alac"
        };
        private static readonly HashSet<string> _lossyExt = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".aac", ".m4a", ".mp4", ".ogg", ".oga", ".opus", ".wma"
        };

        // 高分辨率阈值：≥88.2kHz 或 ≥24bit；高码率有损门槛 320kbps（MP3 上限档）
        private const int HiResMinSampleRate = 88200;
        private const int HiResMinBits = 24;
        private const int LossyHighQualityKbps = 320;

        public static TapeGrade ResolveTapeGrade(TrackInfo track)
        {
            if (track == null) return TapeGrade.StandardJhf;

            string ext = track.Extension;
            bool lossless = _losslessExt.Contains(ext);
            bool lossy = _lossyExt.Contains(ext);
            // 未知容器不臆断，落标准带
            if (!lossless && !lossy) return TapeGrade.StandardJhf;

            int rate = track.SourceSampleRate > 0 ? track.SourceSampleRate : track.SampleRate;
            int bits = track.SourceBitsPerSample > 0 ? track.SourceBitsPerSample : track.BitsPerSample;
            int br = track.SourceBitrateKbps;
            int ch = track.SourceChannels > 0 ? track.SourceChannels : track.Channels;

            if (lossless)
            {
                // 高分辨率：无损 + 高采样率或高位深
                if (rate >= HiResMinSampleRate || bits >= HiResMinBits)
                {
                    // 码率已知但低于无损应有水平，反证降级到 CD 级
                    int floor = LosslessBitrateFloor(rate, bits, ch);
                    if (br > 0 && floor > 0 && br < floor) return TapeGrade.CdUcx;
                    return TapeGrade.HiResMetallic;
                }

                // 非高分辨率无损：码率已知但明显低于无损下限，视为标注/转码不符，按低质有损处理
                int floorCd = LosslessBitrateFloor(rate, bits, ch);
                if (br > 0 && floorCd > 0 && br < floorCd) return TapeGrade.StandardJhf;
                return TapeGrade.CdUcx;
            }

            // 有损：高码率（≥320kbps）给 CD 级，其余/未知码率落标准带
            if (br >= LossyHighQualityKbps) return TapeGrade.CdUcx;
            return TapeGrade.StandardJhf;
        }

        /// <summary>按采样率/位深/声道估算无损码率下限（kbps），用于反证标注不符；参数缺失返回 0。</summary>
        private static int LosslessBitrateFloor(int rate, int bits, int channels)
        {
            if (rate <= 0 || bits <= 0) return 0;
            int ch = channels > 0 ? channels : 2;
            int nominalKbps = rate * bits * ch / 8 / 1000;
            return Math.Max(0, (int)(nominalKbps * 0.55));
        }

        public static void DrawWalkmanButton(Graphics g, Rectangle bounds, ThemePalette p,
                                              bool hover, bool pressed, bool active,
                                              bool circularRing, float radius)
        {
            if (bounds.Width <= 2 || bounds.Height <= 2) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            int dy = pressed ? 1 : 0;
            var body = new Rectangle(bounds.X, bounds.Y + dy, bounds.Width, bounds.Height);

            if (circularRing)
            {
                int d = Math.Min(body.Width, body.Height) - 2;
                var circle = new Rectangle(body.X + (body.Width - d) / 2, body.Y + (body.Height - d) / 2, d, d);

                if (hover || pressed || active)
                {
                    using var fillB = new SolidBrush(Color.FromArgb(pressed ? 46 : (hover ? 26 : 16), p.TextPrimary));
                    g.FillEllipse(fillB, circle);
                }

                float ringW = active ? 2.1f : 1.6f;
                Color ringCol = active
                    ? p.TextPrimary
                    : (hover ? p.TextPrimary : Color.FromArgb(p.IsDark ? 195 : 150, p.TextSecondary));
                using var ringPen = new Pen(ringCol, ringW);
                g.DrawEllipse(ringPen, circle);
            }
            else
            {
                using var path = ColorUtil.RoundRect(body, radius);
                if (hover || pressed || active)
                {
                    using var bgB = new SolidBrush(Color.FromArgb(pressed ? 42 : (active ? 28 : 18), p.TextPrimary));
                    g.FillPath(bgB, path);
                }
                if (active)
                {
                    using var bp = new Pen(Color.FromArgb(145, p.TextPrimary), 1.2f);
                    g.DrawPath(bp, path);
                }
            }
        }

        public static void DrawIcon(Graphics g, Rectangle body, SkeuoIcon icon, ThemePalette p,
                                    bool pressed, bool active, bool largeTransport = false)
        {
            if (icon == SkeuoIcon.None || body.Width <= 4 || body.Height <= 4) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fg = pressed
                ? ColorUtil.Blend(p.TextPrimary, p.WindowBg, 0.25f)
                : (active ? p.TextPrimary : Color.FromArgb(p.IsDark ? 215 : 65, p.TextPrimary));

            float cx = body.X + body.Width / 2f;
            float cy = body.Y + body.Height / 2f;
            float scale = largeTransport ? 0.26f : 0.30f;
            float u = Math.Min(body.Width, body.Height) * scale;
            float strokeW = Math.Max(1.6f, u * (largeTransport ? 0.24f : 0.22f));

            using var brush = new SolidBrush(fg);
            using var pen = new Pen(fg, strokeW)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };

            
          switch (icon)
            {
                case SkeuoIcon.Play:
                    using (var path = new GraphicsPath())
                    {
                        path.AddPolygon(new[]
                        {
                            new PointF(cx - u * 0.50f, cy - u * 0.95f),
                            new PointF(cx + u * 0.92f, cy),
                            new PointF(cx - u * 0.50f, cy + u * 0.95f)
                        });
                        g.FillPath(brush, path);
                    }
                    break;

                case SkeuoIcon.Pause:
                    {
                        float bw = u * 0.36f, bh = u * 1.75f, gap = u * 0.34f;
                        g.FillRectangle(brush, cx - gap - bw, cy - bh / 2f, bw, bh);
                        g.FillRectangle(brush, cx + gap, cy - bh / 2f, bw, bh);
                    }
                    break;

                case SkeuoIcon.Prev:
                    {
                        float barX = cx - u * 0.78f;
                        float barH = u * 1.65f;
                        g.FillRectangle(brush, barX, cy - barH / 2f, Math.Max(2f, strokeW * 1.05f), barH);
                        using var tri = new GraphicsPath();
                        tri.AddPolygon(new[]
                        {
                            new PointF(cx + u * 0.76f, cy - u * 0.84f),
                            new PointF(cx - u * 0.32f, cy),
                            new PointF(cx + u * 0.76f, cy + u * 0.84f)
                        });
                        g.FillPath(brush, tri);
                    }
                    break;

                case SkeuoIcon.Next:
                    {
                        float barX = cx + u * 0.62f;
                        float barH = u * 1.65f;
                        g.FillRectangle(brush, barX, cy - barH / 2f, Math.Max(2f, strokeW * 1.05f), barH);
                        using var tri = new GraphicsPath();
                        tri.AddPolygon(new[]
                        {
                            new PointF(cx - u * 0.76f, cy - u * 0.84f),
                            new PointF(cx + u * 0.32f, cy),
                            new PointF(cx - u * 0.76f, cy + u * 0.84f)
                        });
                        g.FillPath(brush, tri);
                    }
                    break;

                case SkeuoIcon.Folder:
                    {
                        float w = u * 2.15f, h = u * 1.55f;
                        float x = cx - w / 2f, y = cy - h / 2f;
                        using var path = new GraphicsPath();
                        path.AddLine(x, y + h * 0.22f, x + w * 0.38f, y + h * 0.22f);
                        path.AddLine(x + w * 0.48f, y, x + w, y);
                        path.AddLine(x + w, y + h, x, y + h);
                        path.CloseFigure();
                        g.DrawPath(pen, path);
                    }
                    break;

                case SkeuoIcon.Palette:
                    g.DrawEllipse(pen, cx - u * 0.92f, cy - u * 0.92f, u * 1.84f, u * 1.84f);
                    g.FillEllipse(brush, cx - u * 0.28f, cy - u * 0.42f, u * 0.28f, u * 0.28f);
                    g.FillEllipse(brush, cx + u * 0.22f, cy - u * 0.16f, u * 0.28f, u * 0.28f);
                    g.FillEllipse(brush, cx - u * 0.10f, cy + u * 0.24f, u * 0.28f, u * 0.28f);
                    break;

                case SkeuoIcon.AutoColor:
                    g.DrawEllipse(pen, cx - u * 0.85f, cy - u * 0.85f, u * 1.7f, u * 1.7f);
                    g.FillEllipse(brush, cx - u * 0.30f, cy - u * 0.30f, u * 0.6f, u * 0.6f);
                    break;

                case SkeuoIcon.SunMoon:
                    {
                        g.DrawArc(pen, cx - u * 0.82f, cy - u * 0.82f, u * 1.64f, u * 1.64f, 35, 290);
                        g.DrawArc(pen, cx - u * 0.12f, cy - u * 0.92f, u * 1.25f, u * 1.25f, 115, 140);
                    }
                    break;

                case SkeuoIcon.CassetteMode:
                    {
                        float w = u * 2.15f, h = u * 1.45f;
                        float x = cx - w / 2f, y = cy - h / 2f;
                        using var rp = ColorUtil.RoundRect(new RectangleF(x, y, w, h), u * 0.22f);
                        g.DrawPath(pen, rp);
                        float r = u * 0.24f;
                        g.DrawEllipse(pen, cx - u * 0.55f - r, cy - r, r * 2f, r * 2f);
                        g.DrawEllipse(pen, cx + u * 0.55f - r, cy - r, r * 2f, r * 2f);
                    }
                    break;

                case SkeuoIcon.PlaylistDrawer:
                    {
                        float w = u * 2.0f, h = u * 1.55f;
                        float x = cx - w / 2f, y = cy - h / 2f;
                        g.DrawRectangle(pen, x, y, w, h);
                        int cols = 6;
                        float step = w / cols;
                        for (int i = 1; i < cols; i++)
                        {
                            float lx = x + step * i;
                            g.DrawLine(pen, lx, y + h * 0.18f, lx, y + h * 0.82f);
                        }
                    }
                    break;

                case SkeuoIcon.StarOutline:
                    {
                        var pts = new PointF[10];
                        for (int i = 0; i < 10; i++)
                        {
                            double ang = -Math.PI / 2.0 + i * Math.PI / 5.0;
                            float r = (i % 2 == 0) ? u * 1.05f : u * 0.45f;
                            pts[i] = new PointF(cx + (float)(Math.Cos(ang) * r), cy + (float)(Math.Sin(ang) * r));
                        }
                        g.DrawPolygon(pen, pts);
                    }
                    break;

                case SkeuoIcon.RepeatAll:
                case SkeuoIcon.RepeatOne:
                    {
                        float w = u * 1.9f, h = u * 1.15f;
                        float x = cx - w / 2f, y = cy - h / 2f;
                        g.DrawLine(pen, x, y + h * 0.25f, x + w, y + h * 0.25f);
                        g.DrawLine(pen, x + w * 0.76f, y, x + w, y + h * 0.25f);
                        g.DrawLine(pen, x + w * 0.76f, y + h * 0.50f, x + w, y + h * 0.25f);

                        g.DrawLine(pen, x + w, y + h * 0.85f, x, y + h * 0.85f);
                        g.DrawLine(pen, x + w * 0.24f, y + h * 0.60f, x, y + h * 0.85f);
                        g.DrawLine(pen, x + w * 0.24f, y + h * 1.10f, x, y + h * 0.85f);

                        if (icon == SkeuoIcon.RepeatOne)
                        {
                            using var f = new Font("Segoe UI", Math.Max(7f, u * 0.72f), FontStyle.Bold);
                            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                            g.DrawString("1", f, brush, new RectangleF(cx - u, cy - u * 0.55f, u * 2, u * 1.1f), sf);
                        }
                    }
                    break;

                case SkeuoIcon.Shuffle:
                    {
                        float w = u * 1.95f, h = u * 1.25f;
                        float x = cx - w / 2f, y = cy - h / 2f;
                        g.DrawLine(pen, x, y + h * 0.20f, x + w, y + h * 0.85f);
                        g.DrawLine(pen, x, y + h * 0.85f, x + w, y + h * 0.20f);
                        g.DrawLine(pen, x + w * 0.74f, y + h * 0.62f, x + w, y + h * 0.85f);
                        g.DrawLine(pen, x + w * 0.74f, y + h * 0.02f, x + w, y + h * 0.20f);
                    }
                    break;

                case SkeuoIcon.Volume:
                    using (var path = new GraphicsPath())
                    {
                        path.AddPolygon(new[]
                        {
                            new PointF(cx - u * 0.85f, cy - u * 0.35f),
                            new PointF(cx - u * 0.35f, cy - u * 0.35f),
                            new PointF(cx + u * 0.25f, cy - u * 0.85f),
                            new PointF(cx + u * 0.25f, cy + u * 0.85f),
                            new PointF(cx - u * 0.35f, cy + u * 0.35f),
                            new PointF(cx - u * 0.85f, cy + u * 0.35f)
                        });
                        g.FillPath(brush, path);
                    }
                    g.DrawArc(pen, cx + u * 0.1f, cy - u * 0.55f, u * 0.75f, u * 1.1f, -55, 110);
                    break;

                case SkeuoIcon.VinylDisc:
                    g.DrawEllipse(pen, cx - u * 0.92f, cy - u * 0.92f, u * 1.84f, u * 1.84f);
                    g.DrawEllipse(pen, cx - u * 0.55f, cy - u * 0.55f, u * 1.10f, u * 1.10f);
                    g.FillEllipse(brush, cx - u * 0.22f, cy - u * 0.22f, u * 0.44f, u * 0.44f);
                    break;

                case SkeuoIcon.Glass:
                    g.DrawArc(pen, cx - u * 0.85f, cy - u * 0.90f, u * 1.70f, u * 1.70f, 180, 180);
                    g.DrawLine(pen, cx - u * 0.85f, cy - u * 0.05f, cx - u * 0.65f, cy + u * 0.72f);
                    g.DrawLine(pen, cx + u * 0.85f, cy - u * 0.05f, cx + u * 0.65f, cy + u * 0.72f);
                    g.DrawArc(pen, cx - u * 0.65f, cy + u * 0.42f, u * 1.30f, u * 0.60f, 0, 180);
                    g.DrawLine(pen, cx - u * 0.48f, cy - u * 0.08f, cx + u * 0.48f, cy - u * 0.08f);
                    break;
                case SkeuoIcon.LosslessRestore:
                    g.DrawArc(pen, cx - u * 0.92f, cy - u * 0.92f, u * 1.84f, u * 1.84f, 195, 290);
                    g.DrawLine(pen, cx + u * 0.58f, cy - u * 0.86f, cx + u * 0.88f, cy - u * 0.54f);
                    g.DrawLine(pen, cx + u * 0.88f, cy - u * 0.54f, cx + u * 0.48f, cy - u * 0.44f);
                    g.DrawLine(pen, cx - u * 0.36f, cy + u * 0.25f, cx - u * 0.10f, cy - u * 0.32f);
                    g.DrawLine(pen, cx - u * 0.10f, cy - u * 0.32f, cx + u * 0.14f, cy + u * 0.18f);
                    g.DrawLine(pen, cx + u * 0.14f, cy + u * 0.18f, cx + u * 0.40f, cy - u * 0.22f);
                    break;
            }
        }
        public static void DrawFrame(Graphics g, Rectangle r, ThemePalette p, Image cover, bool spinningPhase = false)
        {
            if (r.Width <= 8 || r.Height <= 8) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            float rad = 4f;

            bool drewCover = false;
            if (cover != null)
            {
                try
                {
                    Size sz = cover.Size;
                    if (sz.Width > 0 && sz.Height > 0)
                    {
                        using var clipPath = ColorUtil.RoundRect(r, rad);
                        var oldClip = g.Clip;
                        g.SetClip(clipPath);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(cover, FillCropRect(sz, r));
                        g.Clip = oldClip;
                        drewCover = true;
                    }
                }
                catch
                {
                    drewCover = false;
                }
            }

            if (!drewCover)
            {
                using var path = ColorUtil.RoundRect(r, rad);
                using var sb = new SolidBrush(Color.FromArgb(p.IsDark ? 20 : 255, p.PanelBg));
                g.FillPath(sb, path);
                DrawVinylFallback(g, r, p, spinningPhase);
            }
        }

        public static CassetteLayoutInfo ComputeCassetteLayout(Rectangle bounds)
        {
            float targetRatio = 0.63f;
            int cw = Math.Max(80, bounds.Width);
            int ch = Math.Max(140, bounds.Height);
            if (cw / (float)ch > targetRatio) cw = Math.Max(80, (int)Math.Round(ch * targetRatio));
            else ch = Math.Max(140, (int)Math.Round(cw / targetRatio));
            if (cw > bounds.Width) cw = bounds.Width;
            if (ch > bounds.Height) ch = bounds.Height;
            int x = bounds.X + (bounds.Width - cw) / 2;
            int y = bounds.Y + (bounds.Height - ch) / 2;
            var body = new Rectangle(x, y, cw, ch);

            // 左侧白色标签贴纸（四周留出外壳边距，避免浅色贴到壳边）
            float labX = body.Left + cw * 0.085f;
            float labW = cw * 0.195f;
            float labY = body.Top + ch * 0.095f;
            float labH = ch * 0.81f;
            var sticker = new Rectangle((int)labX, (int)labY, Math.Max(24, (int)labW), Math.Max(60, (int)labH));
            var white = sticker;

            // 中部品级竖条（黑底金字，独立一列，不与机构区重叠）
            float stripX = body.Left + cw * 0.30f;
            float stripW = cw * 0.115f;
            var silver = new Rectangle((int)stripX, sticker.Top, Math.Max(16, (int)stripW), sticker.Height);

            // 中部卷轴/机构区
            float mechX = body.Left + cw * 0.44f;
            float mechW = cw * 0.24f;
            float mechY = body.Top + ch * 0.16f;
            float mechH = ch * 0.68f;
            var mech = new Rectangle((int)mechX, (int)mechY, Math.Max(16, (int)mechW), Math.Max(24, (int)mechH));

            // 两卷轴之间的竖向磁带窗
            float winX = mech.X + mech.Width * 0.18f;
            float winW = mech.Width * 0.64f;
            float winY = mech.Y + mech.Height * 0.39f;
            float winH = mech.Height * 0.22f;
            var win = new Rectangle((int)winX, (int)winY, Math.Max(6, (int)winW), Math.Max(8, (int)winH));

            float reelCx = mech.X + mech.Width * 0.50f;
            float upperCy = mech.Y + mech.Height * 0.22f;
            float lowerCy = mech.Y + mech.Height * 0.78f;
            float hubRadius = Math.Max(4f, Math.Min(mech.Width * 0.26f, mech.Height * 0.13f));

            // 顶部降噪开关区
            var nr = new Rectangle(body.Left + (int)(cw * 0.36f), body.Top + (int)(ch * 0.095f),
                                   Math.Max(20, (int)(cw * 0.20f)), Math.Max(12, (int)(ch * 0.045f)));

            return new CassetteLayoutInfo
            {
                Body = body,
                StickerRect = sticker,
                WhiteLabelRect = white,
                SilverLabelRect = silver,
                NrBoxRect = nr,
                MechRect = mech,
                WindowRect = win,
                UpperReelCenter = new PointF(reelCx, upperCy),
                LowerReelCenter = new PointF(reelCx, lowerCy),
                ReelHubRadius = hubRadius,
                MaxPackRadius = hubRadius * 1.35f
            };
        }

        public static void DrawHiResBadge(Graphics g, RectangleF rect)
        {
            if (rect.Width < 26f || rect.Height < 12f) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            Color goldBorder = Color.FromArgb(228, 186, 76);
            Color goldText = Color.FromArgb(245, 206, 98);
            Color goldBg = Color.FromArgb(238, 22, 19, 13);

            using var path = ColorUtil.RoundRect(rect, 3f);
            using var bgBrush = new SolidBrush(goldBg);
            using var borderPen = new Pen(goldBorder, 1.15f);
            using var textBrush = new SolidBrush(goldText);

            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);

            float topH = rect.Height * 0.56f;
            float botH = rect.Height * 0.40f;

            using var fHiRes = new Font("Segoe UI", Math.Max(6.5f, topH * 0.56f), FontStyle.Bold);
            using var fAudio = new Font("Segoe UI", Math.Max(5.2f, botH * 0.62f), FontStyle.Bold);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            g.DrawString("Hi-Res", fHiRes, textBrush, new RectangleF(rect.X, rect.Y + 0.5f, rect.Width, topH), sf);
            g.DrawString("AUDIO", fAudio, textBrush, new RectangleF(rect.X, rect.Y + topH - 0.5f, rect.Width, botH), sf);
        }

        public static CassetteLayoutInfo DrawSonyCassetteShell(Graphics g, Rectangle bounds, TrackInfo track, ThemePalette palette = null)
        {
            var info = ComputeCassetteLayout(bounds);
            if (bounds.Width < 80 || bounds.Height < 140) return info;

            bool isDark = palette == null || palette.IsDark;
            TapeGrade grade = ResolveTapeGrade(track);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            DrawShell(g, info.Body, isDark, grade);
            DrawLabel(g, info, track, isDark, grade);
            DrawReels(g, info, isDark);
            DrawTextVertical(g, info, track, isDark, grade);

            if (track != null && track.IsHiRes)
            {
                Rectangle body = info.Body;
                float bw = Math.Max(44f, body.Width * 0.16f);
                float bh = Math.Max(18f, body.Height * 0.036f);
                DrawHiResBadge(g, new RectangleF(body.Right - bw - 10f, body.Bottom - bh - 10f, bw, bh));
            }

            return info;
        }

        private static void DrawShell(Graphics g, Rectangle body, bool isDark, TapeGrade grade)
        {
            int cw = body.Width;
            int ch = body.Height;
            float cornerR = Math.Min(12f, cw * 0.035f);

            Color shellLight, shellDark, meshDark, meshRim, outerEdge;
            if (grade == TapeGrade.HiResMetallic)
            {
                // 金属带：暖黑底，金棕网纹
                shellLight = Color.FromArgb(34, 29, 22);
                shellDark  = Color.FromArgb(15, 13, 10);
                meshDark   = Color.FromArgb(26, 22, 16);
                meshRim    = Color.FromArgb(46, 60, 48, 34);
                outerEdge  = Color.FromArgb(120, 70, 60, 44);
            }
            else if (grade == TapeGrade.CdUcx)
            {
                // 铬带：冷黑底
                shellLight = Color.FromArgb(28, 31, 36);
                shellDark  = Color.FromArgb(12, 13, 16);
                meshDark   = Color.FromArgb(22, 25, 30);
                meshRim    = Color.FromArgb(46, 44, 52, 60);
                outerEdge  = Color.FromArgb(120, 50, 56, 66);
            }
            else
            {
                // 标准铁带：中性黑
                shellLight = Color.FromArgb(30, 28, 25);
                shellDark  = Color.FromArgb(13, 12, 11);
                meshDark   = Color.FromArgb(23, 22, 19);
                meshRim    = Color.FromArgb(46, 42, 40, 36);
                outerEdge  = Color.FromArgb(120, 42, 40, 36);
            }

            using var outerShadowPath = ColorUtil.RoundRect(new RectangleF(body.X - 1f, body.Y + 2f, body.Width + 2f, body.Height + 2f), cornerR + 1f);
            using var outerShadowPen = new Pen(Color.FromArgb(isDark ? 160 : 42, 0, 0, 0), 2f);
            g.DrawPath(outerShadowPen, outerShadowPath);

            using var bodyPath = ColorUtil.RoundRect(body, cornerR);
            using (var bodyGrad = new LinearGradientBrush(body, shellLight, shellDark, 38f))
                g.FillPath(bodyGrad, bodyPath);

            using var clipRegion = new Region(bodyPath);
            Region oldClip = g.Clip;
            g.Clip = clipRegion;

            using (var tileBmp = new Bitmap(7, 7, PixelFormat.Format32bppArgb))
            {
                using (var tg = Graphics.FromImage(tileBmp))
                {
                    tg.SmoothingMode = SmoothingMode.AntiAlias;
                    tg.Clear(Color.Transparent);
                    using var bFill = new SolidBrush(meshDark);
                    using var pLight = new Pen(meshRim, 1f);
                    tg.FillRectangle(bFill, 1, 1, 5, 5);
                    tg.DrawLine(pLight, 1, 1, 6, 1);
                    tg.DrawLine(pLight, 1, 1, 1, 6);
                }
                using var texBrush = new TextureBrush(tileBmp, WrapMode.Tile);
                g.FillRectangle(texBrush, body);
            }

            using (var noiseBrush = new TextureBrush(GetNoiseTexture(), WrapMode.Tile))
                g.FillRectangle(noiseBrush, body);

            var innerHighlightRect = new RectangleF(body.X + 1.5f, body.Y + 1.5f, Math.Max(1f, body.Width - 3f), Math.Max(1f, body.Height - 3f));
            using (var innerHiPath = ColorUtil.RoundRect(innerHighlightRect, Math.Max(1f, cornerR - 1f)))
            using (var innerHiPen = new Pen(Color.FromArgb(isDark ? 56 : 115, 255, 255, 255), 1f))
                g.DrawPath(innerHiPen, innerHiPath);

            float screwInset = Math.Max(10f, cw * 0.04f);
            float screwR = screwInset * 0.56f;
            DrawScrew(g, body.Left + screwInset, body.Top + screwInset, screwR, isDark);
            DrawScrew(g, body.Right - screwInset, body.Top + screwInset, screwR, isDark);
            DrawScrew(g, body.Left + screwInset, body.Bottom - screwInset, screwR, isDark);
            DrawScrew(g, body.Right - screwInset, body.Bottom - screwInset, screwR, isDark);

            int guideX = body.Left + (int)(cw * 0.66f);
            int guideW = body.Right - guideX - (int)(cw * 0.03f);
            if (guideW > 14)
            {
                var guideRect = new Rectangle(guideX, body.Top + (int)(ch * 0.10f), guideW, (int)(ch * 0.80f));
                using (var guideBg = new SolidBrush(Color.FromArgb(20, 19, 17)))
                    g.FillRectangle(guideBg, guideRect);

                float bevelW = Math.Max(3f, guideW * 0.24f);
                using (var bevelPoly = new GraphicsPath())
                {
                    bevelPoly.AddPolygon(new[]
                    {
                        new PointF(guideRect.Left, guideRect.Top),
                        new PointF(guideRect.Left + bevelW, guideRect.Top + bevelW),
                        new PointF(guideRect.Left + bevelW, guideRect.Bottom - bevelW),
                        new PointF(guideRect.Left, guideRect.Bottom)
                    });
                    using var bevelBrush = new SolidBrush(Color.FromArgb(isDark ? 44 : 85, 255, 255, 255));
                    g.FillPath(bevelBrush, bevelPoly);
                }

                using (var guideRim = new Pen(Color.FromArgb(62, 255, 252, 240), 0.9f))
                    g.DrawRectangle(guideRim, guideRect);

                // 螺丝孔靠右布置，避开左侧品牌文字列
                float hx = guideRect.Right - guideW * 0.20f;
                float[] hyList =
                {
                    guideRect.Y + guideRect.Height * 0.11f,
                    guideRect.Y + guideRect.Height * 0.30f,
                    guideRect.Y + guideRect.Height * 0.70f,
                    guideRect.Y + guideRect.Height * 0.89f
                };
                float hr = Math.Max(3.2f, guideW * 0.11f);
                foreach (float hy in hyList)
                {
                    var holeRect = new RectangleF(hx - hr, hy - hr, hr * 2f, hr * 2f);
                    using var holeGrad = new LinearGradientBrush(holeRect, Color.FromArgb(6, 6, 6), Color.FromArgb(34, 34, 32), 45f);
                    using var holeRim = new Pen(Color.FromArgb(isDark ? 95 : 145, 255, 255, 255), 0.9f);
                    using var holeInner = new Pen(Color.FromArgb(180, 0, 0, 0), 1f);
                    g.FillEllipse(holeGrad, holeRect);
                    g.DrawEllipse(holeRim, holeRect);
                    if (hr > 4.2f)
                        g.DrawEllipse(holeInner, hx - hr * 0.52f, hy - hr * 0.52f, hr * 1.04f, hr * 1.04f);
                }

                float rArrowX = guideRect.X + guideRect.Width * 0.50f;
                float rArrowY = guideRect.Bottom + ch * 0.045f;
                float rAw = Math.Max(4f, guideW * 0.18f);
                using var rArrowPen = new Pen(Color.FromArgb(isDark ? 115 : 165, 235, 235, 230), 1.4f);
                g.DrawLine(rArrowPen, rArrowX - rAw, rArrowY, rArrowX + rAw, rArrowY);
                g.DrawLine(rArrowPen, rArrowX + rAw * 0.35f, rArrowY - rAw * 0.45f, rArrowX + rAw, rArrowY);
                g.DrawLine(rArrowPen, rArrowX + rAw * 0.35f, rArrowY + rAw * 0.45f, rArrowX + rAw, rArrowY);
            }

            g.Clip = oldClip;

            using var outerPen = new Pen(outerEdge, 1.15f);
            g.DrawPath(outerPen, bodyPath);
        }

        private static void DrawLabel(Graphics g, CassetteLayoutInfo info, TrackInfo track, bool isDark, TapeGrade grade)
        {
            Rectangle sticker = info.StickerRect;
            Rectangle white = info.WhiteLabelRect;
            if (sticker.Width < 12 || sticker.Height < 12) return;

            float sRadius = Math.Min(5f, Math.Min(sticker.Width, sticker.Height) * 0.03f);
            using var stickerPath = ColorUtil.RoundRect(sticker, sRadius);
            using var clipRegion = new Region(stickerPath);
            Region oldClip = g.Clip;
            g.Clip = clipRegion;

            using (var whiteGrad = new LinearGradientBrush(
                new PointF(white.Left, white.Top),
                new PointF(white.Right, white.Bottom),
                Color.FromArgb(248, 247, 243),
                Color.FromArgb(228, 226, 220)))
            {
                g.FillRectangle(whiteGrad, white);
            }

            // 白色标签内部分隔线（标题 / 艺人两栏）
            using (var rulePen = new Pen(Color.FromArgb(120, 120, 116), 1f))
            {
                float rx = white.Left + white.Width * 0.55f;
                g.DrawLine(rulePen, rx, white.Top + 4, rx, white.Bottom - 4);
            }

            Rectangle nr = info.NrBoxRect;
            if (nr.Width > 10 && nr.Height > 8)
            {
                using var nrFont = new Font("Segoe UI", Math.Max(5.2f, sticker.Width * 0.024f), FontStyle.Bold);
                using var nrBrush = new SolidBrush(Color.FromArgb(228, 226, 220));
                using var framePen = new Pen(Color.FromArgb(150, 235, 235, 230), 1f);

                // 降噪文字（竖排两行）
                g.DrawString("NOISE", nrFont, nrBrush, nr.X + 2, nr.Y + 1);
                g.DrawString("REDUCTION", nrFont, nrBrush, nr.X + 2, nr.Y + nr.Height * 0.50f);

                // ON / OFF 两个小开关并排
                float boxW = Math.Max(11f, nr.Width * 0.22f);
                float boxH = nr.Height - 3f;
                float bx1 = nr.Right - boxW * 2f - 4f;
                float bx2 = bx1 + boxW + 3f;
                // ON：白框白底
                g.FillRectangle(new SolidBrush(Color.FromArgb(225, 223, 218)), bx1, nr.Y + 1.5f, boxW, boxH);
                g.DrawRectangle(framePen, bx1, nr.Y + 1.5f, boxW, boxH);
                g.DrawString("ON", nrFont, new SolidBrush(Color.FromArgb(40, 40, 38)), bx1 + 2f, nr.Y + 2.5f);
                // OFF：白框透明底
                g.DrawRectangle(framePen, bx2, nr.Y + 1.5f, boxW, boxH);
                g.DrawString("OFF", nrFont, nrBrush, bx2 + 2f, nr.Y + 2.5f);
            }

            g.Clip = oldClip;

            // 标签外缘柔和过渡：先一圈半透明暗边衔接外壳，再压一条浅色内沿，避免浅色硬边贴壳
            using (var outerSoft = new Pen(Color.FromArgb(55, 0, 0, 0), 2f))
                g.DrawPath(outerSoft, stickerPath);
            using (var innerSoft = new Pen(Color.FromArgb(46, 255, 255, 255), 1f))
                g.DrawPath(innerSoft, stickerPath);
        }

        private static void DrawCassetteMechanismAndWindow(Graphics g, CassetteLayoutInfo info, bool isDark)
        {
            Rectangle mech = info.MechRect;
            Rectangle win = info.WindowRect;
            if (mech.Width < 12 || mech.Height < 20) return;

            using var mechPath = ColorUtil.RoundRect(mech, 4f);
            using var mechGrad = new LinearGradientBrush(
                mech,
                Color.FromArgb(44, 44, 42),
                Color.FromArgb(24, 24, 22),
                0f);
            g.FillPath(mechGrad, mechPath);

            using (var mechShadow = new Pen(Color.FromArgb(145, 0, 0, 0), 1.5f))
                g.DrawPath(mechShadow, mechPath);

            if (win.Width > 4 && win.Height > 4)
            {
                using var winBg = new SolidBrush(Color.FromArgb(165, 22, 22, 20));
                g.FillRectangle(winBg, win);

                using (var gridPen = new Pen(Color.FromArgb(28, 255, 255, 255), 0.7f))
                {
                    for (int gx = win.Left + 5; gx < win.Right; gx += 6)
                        g.DrawLine(gridPen, gx, win.Top, gx, win.Bottom);
                    for (int gy = win.Top + 5; gy < win.Bottom; gy += 6)
                        g.DrawLine(gridPen, win.Left, gy, win.Right, gy);
                }

                // 磁带卷层次横线
                float wcy = win.Y + win.Height * 0.5f;
                using (var tapePen = new Pen(Color.FromArgb(70, 96, 92, 84), 0.7f))
                {
                    for (int i = -2; i <= 2; i++)
                    {
                        float ty = wcy + i * (win.Height * 0.16f);
                        g.DrawLine(tapePen, win.Left + 3, ty, win.Right - 3, ty);
                    }
                }

                using (var glareBrush = new LinearGradientBrush(
                    new PointF(win.Left, win.Top),
                    new PointF(win.Right, win.Bottom),
                    Color.FromArgb(52, 255, 255, 255),
                    Color.FromArgb(6, 255, 255, 255)))
                {
                    g.FillRectangle(glareBrush, win);
                }

                using var winBorder = new Pen(Color.FromArgb(165, 195, 192, 184), 1f);
                g.DrawRectangle(winBorder, win);
            }
        }

        private static void DrawTextVertical(Graphics g, CassetteLayoutInfo info, TrackInfo track, bool isDark, TapeGrade grade)
        {
            Rectangle body = info.Body;
            Rectangle white = info.WhiteLabelRect;
            Rectangle silver = info.SilverLabelRect;

            float cw = body.Width;
            float ch = body.Height;

            using (var sonySideFont = new Font("Segoe UI", Math.Max(6.5f, ch * 0.017f), FontStyle.Bold))
            using (var sonySideBrush = new SolidBrush(isDark ? Color.FromArgb(105, 195, 190, 176) : Color.FromArgb(175, 248, 246, 240)))
            {
                var st = g.Save();
                g.TranslateTransform(body.Left + cw * 0.048f, body.Top + ch * 0.165f);
                g.RotateTransform(-90f);
                g.DrawString("SONY", sonySideFont, sonySideBrush, 0, 0);
                g.Restore(st);
            }

            float arrowX = body.Left + cw * 0.048f;
            float arrowY = body.Bottom - ch * 0.068f;
            float aw = cw * 0.038f;
            using (var arrowPen = new Pen(isDark ? Color.FromArgb(145, 170, 166, 156) : Color.FromArgb(195, 245, 242, 234), 1.5f))
            {
                g.DrawLine(arrowPen, arrowX, arrowY + aw * 0.85f, arrowX, arrowY - aw * 0.55f);
                g.DrawLine(arrowPen, arrowX - aw * 0.5f, arrowY - aw * 0.05f, arrowX, arrowY - aw * 0.65f);
                g.DrawLine(arrowPen, arrowX + aw * 0.5f, arrowY - aw * 0.05f, arrowX, arrowY - aw * 0.65f);
            }

            using (var fIndex = new Font("Segoe UI", Math.Max(6.5f, ch * 0.013f), FontStyle.Regular))
            using (var bIndex = new SolidBrush(Color.FromArgb(85, 85, 82)))
            {
                var stIdx = g.Save();
                g.TranslateTransform(white.Left + white.Width * 0.24f, white.Bottom - 10);
                g.RotateTransform(-90f);
                g.DrawString("INDEX", fIndex, bIndex, 0, 0);
                g.Restore(stIdx);
            }

            string songTitle = track != null ? track.DisplayTitle : "100%ちゅ～学生 (100%中学生)";
            string songArtist = track != null ? track.DisplayArtist : "七森中☆ごらく部";

            float textCenterX = white.Left + white.Width * 0.56f;
            float textCenterY = white.Top + white.Height * 0.52f;
            float textSpanH = white.Height * 0.78f;

            using (var fTitleVert = new Font("Microsoft YaHei UI", Math.Max(8.5f, ch * 0.022f), FontStyle.Bold))
            using (var fSubVert = new Font("Microsoft YaHei UI", Math.Max(7.5f, ch * 0.018f), FontStyle.Regular))
            using (var bVertTitle = new SolidBrush(Color.FromArgb(26, 26, 24)))
            using (var bVertSub = new SolidBrush(Color.FromArgb(52, 52, 48)))
            {
                var stText = g.Save();
                g.TranslateTransform(textCenterX, textCenterY);
                g.RotateTransform(-90f);

                using var sfCenterVert = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                };

                g.DrawString(songTitle, fTitleVert, bVertTitle,
                    new RectangleF(-textSpanH / 2f, -24f, textSpanH, 24f), sfCenterVert);
                g.DrawString(songArtist, fSubVert, bVertSub,
                    new RectangleF(-textSpanH / 2f, 2f, textSpanH, 22f), sfCenterVert);
                g.Restore(stText);
            }

            // 品级 / 型号文案，按参考图分区：中部品级竖条 + 右侧品牌竖排
            string modelCode = grade == TapeGrade.HiResMetallic ? "METALLIC 46"
                             : grade == TapeGrade.CdUcx         ? "UCX 46"
                             : "JHF 46";
            string typeDesc = grade == TapeGrade.HiResMetallic ? "TYPE IV (METAL) POSITION"
                            : grade == TapeGrade.CdUcx         ? "TYPE II (HIGH) POSITION"
                            : "TYPE II (CrO2) POSITION";
            string durationDesc = "46 MINUTES (23 MIN. EACH SIDE)";

            Color modelCol = grade == TapeGrade.HiResMetallic ? Color.FromArgb(214, 172, 66)
                           : grade == TapeGrade.CdUcx         ? Color.FromArgb(126, 144, 170)
                           : Color.FromArgb(150, 148, 142);

            using var fModel = new Font("Segoe UI", Math.Max(9.5f, ch * 0.022f), FontStyle.Bold);
            using var fCompact = new Font("Segoe UI", Math.Max(5.2f, ch * 0.010f), FontStyle.Italic | FontStyle.Bold);
            using var fBrand = new Font("Segoe UI", Math.Max(10.0f, ch * 0.023f), FontStyle.Bold);
            using var fType = new Font("Segoe UI", Math.Max(5.6f, ch * 0.0115f), FontStyle.Bold);
            using var fDur = new Font("Segoe UI", Math.Max(6.0f, ch * 0.0125f), FontStyle.Bold);
            using var bModel = new SolidBrush(modelCol);
            using var bBadgeBg = new SolidBrush(Color.FromArgb(220, 26, 26, 24));
            using var bBadgeFg = new SolidBrush(Color.FromArgb(245, 244, 240));

            // 中部品级竖条：品级与时长沿竖条长度上下排开，避免挤成一道白线
            float stripH = silver.Height;
            float stripWd = silver.Width;
            var stType = g.Save();
            g.TranslateTransform(silver.X + stripWd * 0.5f, silver.Y + stripH * 0.5f);
            g.RotateTransform(-90f);
            using (var sfType = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(typeDesc, fType, bModel,
                    new RectangleF(-stripH * 0.46f, -stripWd * 0.39f, stripH * 0.44f, stripWd * 0.78f), sfType);
                g.DrawString(durationDesc, fDur, bModel,
                    new RectangleF(stripH * 0.02f, -stripWd * 0.39f, stripH * 0.44f, stripWd * 0.78f), sfType);
            }
            g.Restore(stType);

            // 右侧品牌区：型号在上、箭头居中、SONY 在下（文字列靠左，螺丝孔靠右）
            float panelX = body.Left + cw * 0.69f;
            float panelW = cw * 0.17f;
            float panelCx = panelX + panelW * 0.5f;

            var stTop = g.Save();
            g.TranslateTransform(panelCx, body.Top + ch * 0.24f);
            g.RotateTransform(-90f);
            g.DrawString(modelCode, fModel, bModel, -44f, -13f);
            g.Restore(stTop);

            float arrCy = body.Top + ch * 0.50f;
            float arrW = Math.Max(10f, panelW * 0.62f);
            float arrH = Math.Max(12f, ch * 0.05f);
            g.FillPolygon(bModel, new[]
            {
                new PointF(panelCx - arrW * 0.5f, arrCy),
                new PointF(panelCx + arrW * 0.05f, arrCy - arrH * 0.55f),
                new PointF(panelCx + arrW * 0.05f, arrCy - arrH * 0.22f),
                new PointF(panelCx + arrW * 0.5f, arrCy - arrH * 0.22f),
                new PointF(panelCx + arrW * 0.5f, arrCy + arrH * 0.22f),
                new PointF(panelCx + arrW * 0.05f, arrCy + arrH * 0.22f),
                new PointF(panelCx + arrW * 0.05f, arrCy + arrH * 0.55f)
            });

            // Compact Cassette 贴片：禁止换行，宽度不足时按比例缩小字号，避免后半截被裁
            float badgeW = cw * 0.24f;
            var badgeRect = new RectangleF(panelCx - badgeW * 0.5f, arrCy + arrH * 0.40f, badgeW, ch * 0.034f);
            g.FillRectangle(bBadgeBg, badgeRect);
            using (var sfBadge = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                float availW = badgeRect.Width - 6f;
                Font fitFont = fCompact;
                SizeF measured = g.MeasureString("Compact Cassette", fCompact, new SizeF(availW, 200f), sfBadge);
                if (measured.Width > availW)
                {
                    float fitSize = Math.Max(4.6f, fCompact.Size * availW / measured.Width);
                    fitFont = new Font("Segoe UI", fitSize, FontStyle.Italic | FontStyle.Bold);
                }
                using (fitFont)
                    g.DrawString("Compact Cassette", fitFont, bBadgeFg, badgeRect, sfBadge);
            }

            var stBot = g.Save();
            g.TranslateTransform(panelCx, body.Top + ch * 0.76f);
            g.RotateTransform(-90f);
            g.DrawString("SONY®", fBrand, bModel, 0f, -13f);
            g.Restore(stBot);

            // 底部 A 面标（金色）
            using var fSideA = new Font("Segoe UI", Math.Max(15f, ch * 0.034f), FontStyle.Bold);
            using var sfA = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("A", fSideA, bModel,
                new RectangleF(body.Left + cw * 0.44f, body.Top + ch * 0.895f, cw * 0.12f, ch * 0.055f), sfA);
        }

        private static void DrawReels(Graphics g, CassetteLayoutInfo info, bool isDark)
        {
            DrawCassetteMechanismAndWindow(g, info, isDark);
            DrawCassetteReel(g, info.UpperReelCenter, 0f, 0.88f, isDark, info.ReelHubRadius, info.MaxPackRadius);
            DrawCassetteReel(g, info.LowerReelCenter, 0f, 0.68f, isDark, info.ReelHubRadius, info.MaxPackRadius);
        }

        public static void DrawCassetteReel(Graphics g, PointF center, float angleDeg, float packRatio, bool isDark, float hubRadius, float maxPackRadius)
        {
            if (maxPackRadius < 5f || hubRadius < 3f) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float packR = maxPackRadius * Math.Max(0.45f, Math.Min(1.05f, packRatio));
            if (packR < hubRadius + 1.5f) packR = hubRadius + 1.5f;
            float hubR = hubRadius;

            using (var tapeBrush = new SolidBrush(isDark ? Color.FromArgb(22, 19, 16) : Color.FromArgb(34, 31, 28)))
                g.FillEllipse(tapeBrush, center.X - packR, center.Y - packR, packR * 2f, packR * 2f);
            using (var groovePen = new Pen(Color.FromArgb(38, 255, 252, 240), 0.7f))
            {
                for (float rr = hubR + 2.5f; rr < packR - 1.5f; rr += 3.0f)
                    g.DrawEllipse(groovePen, center.X - rr, center.Y - rr, rr * 2f, rr * 2f);
            }
            using (var sheenPen = new Pen(Color.FromArgb(46, 255, 250, 235), 1.2f))
                g.DrawArc(sheenPen, center.X - packR + 1f, center.Y - packR + 1f, packR * 2f - 2f, packR * 2f - 2f, 200, 70);

            using (var ringBrush = new SolidBrush(Color.FromArgb(238, 236, 230)))
                g.FillEllipse(ringBrush, center.X - hubR, center.Y - hubR, hubR * 2f, hubR * 2f);

            var st = g.Save();
            g.TranslateTransform(center.X, center.Y);
            g.RotateTransform(angleDeg);

            // 三瓣深色辐条（Y 形）
            int spokes = 3;
            using (var spokePen = new Pen(Color.FromArgb(46, 46, 44), Math.Max(1.8f, hubR * 0.22f)))
            {
                spokePen.StartCap = LineCap.Round; spokePen.EndCap = LineCap.Round;
                for (int i = 0; i < spokes; i++)
                {
                    double a = i * (Math.PI * 2.0 / spokes) - Math.PI / 2.0;
                    float x1 = (float)(Math.Cos(a) * hubR * 0.30f), y1 = (float)(Math.Sin(a) * hubR * 0.30f);
                    float x2 = (float)(Math.Cos(a) * hubR * 0.86f), y2 = (float)(Math.Sin(a) * hubR * 0.86f);
                    g.DrawLine(spokePen, x1, y1, x2, y2);
                }
            }
            // 中心暗孔
            float innerHoleR = hubR * 0.34f;
            using (var holeBrush = new SolidBrush(Color.FromArgb(28, 28, 26)))
                g.FillEllipse(holeBrush, -innerHoleR, -innerHoleR, innerHoleR * 2f, innerHoleR * 2f);

            g.Restore(st);
            using var outerRingPen = new Pen(Color.FromArgb(95, 255, 255, 255), 1f);
            g.DrawEllipse(outerRingPen, center.X - hubR, center.Y - hubR, hubR * 2f, hubR * 2f);
        }

        private static void DrawScrew(Graphics g, float cx, float cy, float r, bool isDark = true)
        {
            if (r < 2f) return;
            var rect = new RectangleF(cx - r, cy - r, r * 2f, r * 2f);
            using var grad = new LinearGradientBrush(
                rect,
                isDark ? Color.FromArgb(68, 68, 64) : Color.FromArgb(148, 146, 140),
                isDark ? Color.FromArgb(20, 20, 18) : Color.FromArgb(68, 66, 62),
                45f);
            using var rim = new Pen(isDark ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(165, 255, 255, 255), 0.9f);
            using var shadowRing = new Pen(Color.FromArgb(160, 0, 0, 0), 1.3f);
            using var slot = new Pen(isDark ? Color.FromArgb(190, 8, 8, 8) : Color.FromArgb(185, 20, 20, 18), Math.Max(1.1f, r * 0.28f));

            g.DrawEllipse(shadowRing, cx - r - 0.6f, cy - r - 0.6f, r * 2f + 1.2f, r * 2f + 1.2f);
            g.FillEllipse(grad, rect);
            g.DrawEllipse(rim, rect);
            float d = r * 0.55f;
            g.DrawLine(slot, cx - d, cy - d, cx + d, cy + d);
            g.DrawLine(slot, cx - d, cy + d, cx + d, cy - d);
        }

        private static RectangleF FillCropRect(Size imgSize, Rectangle dest)
        {
            float iw = Math.Max(1f, imgSize.Width);
            float ih = Math.Max(1f, imgSize.Height);
            float scale = Math.Max(dest.Width / iw, dest.Height / ih);
            float sw = iw * scale;
            float sh = ih * scale;
            float sx = dest.X + (dest.Width - sw) / 2f;
            float sy = dest.Y + (dest.Height - sh) / 2f;
            return new RectangleF(sx, sy, sw, sh);
        }

        private static void DrawVinylFallback(Graphics g, Rectangle r, ThemePalette p, bool spinningPhase)
        {
            int d = Math.Min(r.Width, r.Height) - 18;
            if (d < 36) return;
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            var disc = new RectangleF(cx - d / 2f, cy - d / 2f, d, d);

            using (var db = new SolidBrush(Color.FromArgb(p.IsDark ? 24 : 36, 38, 42)))
                g.FillEllipse(db, disc);

            using (var gp = new Pen(Color.FromArgb(p.IsDark ? 24 : 20, p.TextPrimary), 1f))
            {
                for (float rad = d * 0.22f; rad < d * 0.46f; rad += Math.Max(4f, d * 0.032f))
                    g.DrawEllipse(gp, cx - rad, cy - rad, rad * 2f, rad * 2f);
            }

            float lr = d * 0.16f;
            using (var lb = new SolidBrush(p.AccentSoft))
                g.FillEllipse(lb, cx - lr, cy - lr, lr * 2f, lr * 2f);
            using (var lp = new Pen(Color.FromArgb(90, p.TextSecondary), 1f))
                g.DrawEllipse(lp, cx - lr, cy - lr, lr * 2f, lr * 2f);

            float hr = Math.Max(3f, d * 0.032f);
            using (var hb = new SolidBrush(p.WindowBg))
                g.FillEllipse(hb, cx - hr, cy - hr, hr * 2f, hr * 2f);

            if (spinningPhase)
            {
                using var sp = new Pen(Color.FromArgb(65, p.TextPrimary), 1.4f);
                g.DrawArc(sp, disc.X + 4, disc.Y + 4, disc.Width - 8, disc.Height - 8, -35, 70);
            }
        }

        // ===================== 随身 CD 机（D-Z555 风格） =====================

        public static void DrawCompactDiscStage(Graphics g, Rectangle bounds, TrackInfo track, TapeGrade grade,
                                                float angleDeg, float armPos, bool isPlaying,
                                                long currentMs, long totalMs, ThemePalette p)
        {
            if (bounds.Width < 80 || bounds.Height < 100) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var body = new RectangleF(bounds.X + 8f, bounds.Y + 8f, bounds.Width - 16f, bounds.Height - 16f);

            // 机身外投影
            var bodyShadow = new RectangleF(body.X + 3f, body.Y + 5f, body.Width, body.Height);
            using (var bsPath = ColorUtil.RoundRect(bodyShadow, 8f))
            using (var bsBrush = new SolidBrush(Color.FromArgb(50, 0, 0, 0)))
                g.FillPath(bsBrush, bsPath);

            // 奶白机身（顶部受光渐变）
            using (var bodyPath = ColorUtil.RoundRect(body, 8f))
            using (var bodyGrad = new LinearGradientBrush(body, Color.FromArgb(245, 240, 230), Color.FromArgb(221, 215, 200), 90f))
            {
                g.FillPath(bodyGrad, bodyPath);
                using (var rim = new Pen(Color.FromArgb(110, 176, 168, 152), 1f))
                    g.DrawPath(rim, bodyPath);
                using (var hi = new Pen(Color.FromArgb(110, 255, 255, 255), 1f))
                    g.DrawLine(hi, body.X + 8f, body.Y + 1f, body.Right - 8f, body.Y + 1f);
            }

            // 顶部探出的装饰电源线（贝塞尔垂坠，面板边界裁切）
            DrawCableDecoration(g, body);

            float wellR = Math.Min(body.Width, body.Height) * 0.40f;
            var wellC = new PointF(body.X + body.Width * 0.42f, body.Y + body.Height * 0.50f);

            // 凹槽：外壁阴影 + 内底受光
            using (var wellOuter = new SolidBrush(Color.FromArgb(172, 164, 146)))
                g.FillEllipse(wellOuter, wellC.X - wellR, wellC.Y - wellR, wellR * 2f, wellR * 2f);
            using (var wellIn = new SolidBrush(Color.FromArgb(236, 231, 218)))
                g.FillEllipse(wellIn, wellC.X - wellR + 5f, wellC.Y - wellR + 5f, (wellR - 5f) * 2f, (wellR - 5f) * 2f);
            using (var wellTop = new Pen(Color.FromArgb(120, 255, 255, 255), 1f))
                g.DrawArc(wellTop, wellC.X - wellR + 5f, wellC.Y - wellR + 5f, (wellR - 5f) * 2f, (wellR - 5f) * 2f, 180f, 170f);

            DrawCdFace(g, wellC, wellR * 0.90f, track, grade, angleDeg, p);

            // 中央主轴夹持座（静态不转，带厚度、卡扣齿与定位孔）
            float hubR = wellR * 0.17f;
            using (var hubSh = new SolidBrush(Color.FromArgb(45, 0, 0, 0)))
                g.FillEllipse(hubSh, wellC.X - hubR + 1.5f, wellC.Y - hubR + 2.5f, hubR * 2f, hubR * 2f);
            using (var hubGrad = new LinearGradientBrush(
                new RectangleF(wellC.X - hubR, wellC.Y - hubR, hubR * 2f, hubR * 2f),
                Color.FromArgb(248, 243, 232), Color.FromArgb(222, 216, 203), 90f))
                g.FillEllipse(hubGrad, wellC.X - hubR, wellC.Y - hubR, hubR * 2f, hubR * 2f);
            using (var hubRim = new Pen(Color.FromArgb(110, 166, 158, 144), 1f))
                g.DrawEllipse(hubRim, wellC.X - hubR, wellC.Y - hubR, hubR * 2f, hubR * 2f);
            // 外圈卡扣齿
            for (int i = 0; i < 6; i++)
            {
                double a = (i * 60.0 - 90.0) * Math.PI / 180.0;
                float dx = wellC.X + (float)Math.Cos(a) * hubR * 0.86f;
                float dy = wellC.Y + (float)Math.Sin(a) * hubR * 0.86f;
                using var tooth = new SolidBrush(Color.FromArgb(150, 144, 130));
                g.FillEllipse(tooth, dx - 1.6f, dy - 1.6f, 3.2f, 3.2f);
            }
            // 橙色定位点
            for (int i = 0; i < 5; i++)
            {
                double a = (i * 72.0 - 90.0) * Math.PI / 180.0;
                float dx = wellC.X + (float)Math.Cos(a) * hubR * 0.55f;
                float dy = wellC.Y + (float)Math.Sin(a) * hubR * 0.55f;
                using var dot = new SolidBrush(Color.FromArgb(224, 124, 48));
                g.FillEllipse(dot, dx - 2f, dy - 2f, 4f, 4f);
            }
            float hr = Math.Max(2.5f, hubR * 0.28f);
            using (var holeRing = new SolidBrush(Color.FromArgb(120, 114, 100)))
                g.FillEllipse(holeRing, wellC.X - hr - 1.2f, wellC.Y - hr - 1.2f, (hr + 1.2f) * 2f, (hr + 1.2f) * 2f);
            using (var hole = new SolidBrush(Color.FromArgb(52, 48, 42)))
                g.FillEllipse(hole, wellC.X - hr, wellC.Y - hr, hr * 2f, hr * 2f);

            // 横向机构槽 + 黑色小机构块
            float slotY = wellC.Y;
            float slotX = wellC.X + hubR * 0.9f;
            float slotW = body.X + body.Width * 0.34f - slotX;
            if (slotW > 8f)
            {
                using (var slot = new SolidBrush(Color.FromArgb(40, 38, 34)))
                    g.FillRectangle(slot, slotX, slotY - 3.5f, slotW, 7f);
                using (var mech = new SolidBrush(Color.FromArgb(18, 18, 16)))
                    g.FillRectangle(mech, slotX + slotW * 0.28f, slotY - 5f, 16f, 10f);
                using var fA = new Font("Segoe UI", Math.Max(5f, hubR * 0.34f), FontStyle.Bold);
                g.DrawString("A", fA, new SolidBrush(Color.FromArgb(200, 200, 196)), slotX + slotW * 0.28f, slotY - 5f);
            }

            // 轮毂下方异形板轮廓 + 两个定位孔
            var plate = new[]
            {
                new PointF(wellC.X - hubR * 0.9f, wellC.Y + hubR * 0.9f),
                new PointF(wellC.X - hubR * 0.9f, wellC.Y + hubR * 1.7f),
                new PointF(wellC.X + hubR * 0.2f, wellC.Y + hubR * 1.7f),
                new PointF(wellC.X + hubR * 0.2f, wellC.Y + hubR * 2.2f),
                new PointF(wellC.X + hubR * 1.4f, wellC.Y + hubR * 2.2f),
                new PointF(wellC.X + hubR * 1.4f, wellC.Y + hubR * 1.1f),
            };
            using (var platePen = new Pen(Color.FromArgb(110, 142, 134, 120), 1f))
                g.DrawPolygon(platePen, plate);
            foreach (float px in new[] { wellC.X - hubR * 0.3f, wellC.X + hubR * 0.5f })
            {
                using var pin = new SolidBrush(Color.FromArgb(120, 116, 106));
                g.FillEllipse(pin, px - 1.6f, wellC.Y + hubR * 1.3f - 1.6f, 3.2f, 3.2f);
            }

            // 右侧按键列（凸起，带顶部高光；播放态对应键暖橙激活）
            float keyX = body.X + body.Width * 0.86f;
            float keyW = body.Width * 0.10f;
            const int playKey = 2;
            for (int i = 0; i < 5; i++)
            {
                float ky = body.Y + body.Height * (0.16f + i * 0.14f);
                var kRect = new RectangleF(keyX, ky, keyW, 8f);
                using var kp = ColorUtil.RoundRect(kRect, 2.5f);
                bool active = isPlaying && i == playKey;
                using var kb = new SolidBrush(active ? Color.FromArgb(224, 124, 48) : Color.FromArgb(34, 33, 30));
                g.FillPath(kb, kp);
                using var kHi = new Pen(Color.FromArgb(active ? 160 : 70, 255, 255, 255), 1f);
                g.DrawLine(kHi, keyX + 1f, ky + 1f, keyX + keyW - 1f, ky + 1f);
                if (i == 3)
                    using (var acc = new Pen(Color.FromArgb(224, 124, 48), 1.4f))
                        g.DrawLine(acc, keyX, ky + 4f, keyX + keyW, ky + 4f);
            }

            // 底部 LCD 窗（七段 LED 数码管：实时进度 / 总时长）
            var lcd = new RectangleF(body.X + body.Width * 0.25f, body.Bottom - 22f, body.Width * 0.50f, 20f);
            using (var lcdOuter = new SolidBrush(Color.FromArgb(90, 84, 72)))
                g.FillRectangle(lcdOuter, lcd.X - 1f, lcd.Y - 1f, lcd.Width + 2f, lcd.Height + 2f);
            using (var lcdBg = new SolidBrush(Color.FromArgb(20, 19, 16)))
                g.FillRectangle(lcdBg, lcd);
            using (var lcdGlare = new SolidBrush(Color.FromArgb(20, 255, 255, 255)))
                g.FillRectangle(lcdGlare, lcd.X + 2f, lcd.Y + 1.5f, lcd.Width - 4f, 2.5f);
            DrawLedClock(g, lcd, currentMs, totalMs);

            // 左下红色机型标
            using var fLogo = new Font("Segoe UI", 6f, FontStyle.Bold);
            g.DrawString("R300", fLogo, new SolidBrush(Color.FromArgb(196, 64, 52)), body.X + 6f, body.Bottom - 14f);
        }

        private static void DrawCableDecoration(Graphics g, RectangleF body)
        {
            float portX = body.X + 8f;

            // 防折弯护套（出线头）
            var boot = new RectangleF(portX - 5f, body.Top - 1f, 10f, 8f);
            using (var bootPath = ColorUtil.RoundRect(boot, 2.5f))
            using (var bootBrush = new SolidBrush(Color.FromArgb(52, 50, 46)))
                g.FillPath(bootBrush, bootPath);
            using (var bootRidge = new Pen(Color.FromArgb(30, 28, 26), 1f))
                g.DrawLine(bootRidge, boot.X + 1f, boot.Y + 3f, boot.Right - 1f, boot.Y + 3f);
            using (var bootHi = new Pen(Color.FromArgb(50, 150, 148, 140), 1f))
                g.DrawLine(bootHi, boot.X + 1.5f, boot.Y + 1f, boot.Right - 1.5f, boot.Y + 1f);

            // 贝塞尔垂坠线：沿机身左外缘走线，不进入光盘范围；尾端超出底边被裁切
            var p0 = new PointF(portX, body.Top + 7f);
            var p1 = new PointF(body.X + 4f, body.Top + 18f);
            var p2 = new PointF(body.X - 4f, body.Top + body.Height * 0.45f);
            var p3 = new PointF(body.X - 2f, body.Bottom + 26f);

            var st = g.Save();
            g.SetClip(body);
            // 偏移投影
            using (var sh = new Pen(Color.FromArgb(45, 0, 0, 0), 5.5f))
            {
                sh.StartCap = LineCap.Round;
                sh.EndCap = LineCap.Round;
                g.DrawBezier(sh,
                    p0 + new SizeF(2.5f, 3f), p1 + new SizeF(2.5f, 3f),
                    p2 + new SizeF(2.5f, 3f), p3 + new SizeF(2.5f, 3f));
            }
            // 深色线身
            using (var cable = new Pen(Color.FromArgb(44, 42, 40), 4f))
            {
                cable.StartCap = LineCap.Round;
                cable.EndCap = LineCap.Round;
                g.DrawBezier(cable, p0, p1, p2, p3);
            }
            // 上缘细高光
            using (var hi = new Pen(Color.FromArgb(70, 150, 148, 140), 1.2f))
            {
                hi.StartCap = LineCap.Round;
                hi.EndCap = LineCap.Round;
                g.DrawBezier(hi,
                    p0 + new SizeF(-1f, -1f), p1 + new SizeF(-1f, -1f),
                    p2 + new SizeF(-1f, -1f), p3 + new SizeF(-1f, -1f));
            }
            g.Restore(st);
        }

        private static string ToClock(long ms)
        {
            if (ms < 0) ms = 0;
            long totalSec = ms / 1000L;
            long mm = totalSec / 60L;
            long ss = totalSec % 60L;
            return mm.ToString("00") + ":" + ss.ToString("00");
        }

        private static readonly Dictionary<char, string> LedSegments = new Dictionary<char, string>
        {
            ['0'] = "abcdef", ['1'] = "bc", ['2'] = "abged", ['3'] = "abgcd", ['4'] = "fgbc",
            ['5'] = "afgcd", ['6'] = "afgedc", ['7'] = "abc", ['8'] = "abcdefg", ['9'] = "abcdfg"
        };

        private static void DrawLedClock(Graphics g, RectangleF rect, long curMs, long totalMs)
        {
            Color lit = Color.FromArgb(64, 224, 192);
            Color off = Color.FromArgb(24, 48, 44);
            float h = rect.Height - 4f;
            float dw = h * 0.56f;   // 单个数字宽
            float cw = h * 0.28f;   // 冒号宽
            float dGap = h * 0.22f; // 数字间距
            float groupGap = h * 0.7f;
            float groupW = dw * 4f + dGap * 3f + cw + dGap;
            float totalW = groupW * 2f + groupGap;
            float x = rect.X + (rect.Width - totalW) / 2f;
            float y = rect.Y + (rect.Height - h) / 2f;
            x = DrawLedGroup(g, ToClock(curMs), x, y, h, dw, cw, dGap, lit, off);
            x += groupGap;
            DrawLedGroup(g, ToClock(totalMs), x, y, h, dw, cw, dGap, lit, off);
        }

        private static float DrawLedGroup(Graphics g, string text, float x, float y, float h, float dw, float cw, float dGap, Color lit, Color off)
        {
            foreach (char ch in text)
            {
                bool colon = ch == ':';
                float w = colon ? cw : dw;
                DrawLedDigit(g, ch, new RectangleF(x, y, w, h), lit, off);
                x += w + (colon ? dGap * 0.6f : dGap);
            }
            return x;
        }

        private static void DrawLedDigit(Graphics g, char ch, RectangleF box, Color lit, Color off)
        {
            float w = box.Width, h = box.Height;
            float t = Math.Max(1.2f, h * 0.18f);
            if (ch == ':')
            {
                using var dot = new SolidBrush(lit);
                g.FillEllipse(dot, box.X + w / 2f - t * 0.5f, box.Y + h * 0.22f - t * 0.5f, t, t);
                g.FillEllipse(dot, box.X + w / 2f - t * 0.5f, box.Y + h * 0.72f - t * 0.5f, t, t);
                return;
            }
            var segs = new Dictionary<char, float[]>
            {
                ['a'] = new[] { t, 0f, w - t, 0f },
                ['g'] = new[] { t, h / 2f, w - t, h / 2f },
                ['d'] = new[] { t, h, w - t, h },
                ['f'] = new[] { 0f, t, 0f, h / 2f },
                ['b'] = new[] { w, t, w, h / 2f },
                ['e'] = new[] { 0f, h / 2f, 0f, h - t },
                ['c'] = new[] { w, h / 2f, w, h - t },
            };
            string on = LedSegments.TryGetValue(ch, out var s) ? s : "";
            foreach (var kv in segs)
            {
                bool litOn = on.IndexOf(kv.Key) >= 0;
                float[] v = kv.Value;
                using var pen = new Pen(litOn ? lit : off, t);
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, box.X + v[0], box.Y + v[1], box.X + v[2], box.Y + v[3]);
            }
        }

        private static void DrawCdFace(Graphics g, PointF c, float r, TrackInfo track, TapeGrade grade, float angleDeg, ThemePalette p)
        {
            Color baseCol, lightCol, edgeCol, titleCol, artCol, grooveCol;
            switch (grade)
            {
                case TapeGrade.HiResMetallic: // 香槟金属
                    baseCol = Color.FromArgb(214, 202, 172); lightCol = Color.FromArgb(246, 240, 220);
                    edgeCol = Color.FromArgb(214, 172, 66); titleCol = Color.FromArgb(64, 50, 26);
                    artCol = Color.FromArgb(110, 92, 58); grooveCol = Color.FromArgb(26, 120, 100, 60);
                    break;
                case TapeGrade.CdUcx: // 经典银白
                    baseCol = Color.FromArgb(198, 203, 208); lightCol = Color.FromArgb(242, 244, 246);
                    edgeCol = Color.FromArgb(236, 238, 240); titleCol = Color.FromArgb(48, 48, 50);
                    artCol = Color.FromArgb(86, 86, 90); grooveCol = Color.FromArgb(26, 70, 74, 80);
                    break;
                default: // 哑银
                    baseCol = Color.FromArgb(168, 171, 176); lightCol = Color.FromArgb(196, 199, 203);
                    edgeCol = Color.FromArgb(184, 186, 190); titleCol = Color.FromArgb(44, 44, 46);
                    artCol = Color.FromArgb(78, 78, 82); grooveCol = Color.FromArgb(24, 56, 58, 62);
                    break;
            }

            // 盘面投影
            using (var sh = new SolidBrush(Color.FromArgb(38, 0, 0, 0)))
                g.FillEllipse(sh, c.X - r + 2f, c.Y - r + 3f, r * 2f, r * 2f);

            // 金属基底渐变（固定不转）
            using (var baseBrush = new LinearGradientBrush(
                new RectangleF(c.X - r, c.Y - r, r * 2f, r * 2f), lightCol, baseCol, 120f))
                g.FillEllipse(baseBrush, c.X - r, c.Y - r, r * 2f, r * 2f);

            // 浅色内环（Hub Ring，被中央夹持座盖住）
            using (var inner = new SolidBrush(Color.FromArgb(150, 255, 255, 255)))
                g.FillEllipse(inner, c.X - r * 0.24f, c.Y - r * 0.24f, r * 0.48f, r * 0.48f);

            // —— 以下随盘面整体真旋转 ——
            var st = g.Save();
            g.TranslateTransform(c.X, c.Y);
            g.RotateTransform(angleDeg);
            g.TranslateTransform(-c.X, -c.Y);

            // 细密光栅纹
            using (var groove = new Pen(grooveCol, 0.7f))
                for (float rad = r * 0.30f; rad < r * 0.94f; rad += Math.Max(3.5f, r * 0.055f))
                    g.DrawEllipse(groove, c.X - rad, c.Y - rad, rad * 2f, rad * 2f);

            // 彩虹/金属扫光：三段不同色弧带随盘转动
            Color[] sweepCols = grade == TapeGrade.HiResMetallic
                ? new[] { Color.FromArgb(70, 214, 172, 66), Color.FromArgb(55, 120, 160, 220), Color.FromArgb(45, 160, 110, 180) }
                : new[] { Color.FromArgb(60, 180, 190, 210), Color.FromArgb(50, 170, 160, 200), Color.FromArgb(45, 150, 140, 180) };
            for (int k = 0; k < 3; k++)
            {
                using var sw = new Pen(sweepCols[k], 2.2f);
                g.DrawArc(sw, c.X - r + 3f, c.Y - r + 3f, r * 2f - 6f, r * 2f - 6f, 190f + k * 24f, 18f);
            }

            if (track != null)
            {
                using var sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                };
                float tSize = Math.Max(6f, r * 0.10f);
                using (var fTitle = new Font("Microsoft YaHei UI", tSize, FontStyle.Bold))
                using (var bTitle = new SolidBrush(titleCol))
                    g.DrawString(track.DisplayTitle, fTitle, bTitle, new RectangleF(c.X - r * 0.82f, c.Y - r * 0.34f, r * 1.64f, r * 0.22f), sf);
                using (var fArt = new Font("Microsoft YaHei UI", tSize * 0.82f, FontStyle.Regular))
                using (var bArt = new SolidBrush(artCol))
                    g.DrawString(track.DisplayArtist, fArt, bArt, new RectangleF(c.X - r * 0.82f, c.Y + r * 0.30f, r * 1.64f, r * 0.20f), sf);
            }

            g.Restore(st);

            // 外缘 Rim + 左上高光
            using (var edgePen = new Pen(edgeCol, 1.6f))
                g.DrawEllipse(edgePen, c.X - r, c.Y - r, r * 2f, r * 2f);
            using (var edgeHi = new Pen(Color.FromArgb(120, 255, 255, 255), 1.2f))
                g.DrawArc(edgeHi, c.X - r + 1f, c.Y - r + 1f, r * 2f - 2f, r * 2f - 2f, 180f, 80f);
        }

        // 四角十字螺丝（银灰金属，每颗反光面不同；rustEdge 带锈边）
        private static void DrawCornerScrew(Graphics g, PointF center, float radius, int variant, bool rustEdge)
        {
            var headRect = new RectangleF(-radius, -radius, radius * 2f, radius * 2f);
            float[] gradAngles = { 35f, 120f, 200f, 300f };
            float[] hiAngles = { 200f, 30f, 120f, 260f };
            float[] slotRots = { 0f, 18f, -12f, 30f };

            // 落影
            using (var sh = new SolidBrush(Color.FromArgb(50, 0, 0, 0)))
                g.FillEllipse(sh, -radius + 1.5f, -radius + 2f, radius * 2f, radius * 2f);

            var st = g.Save();
            g.TranslateTransform(center.X, center.Y);

            // 金属头渐变（角度随变体）
            using (var headGrad = new LinearGradientBrush(headRect,
                Color.FromArgb(182, 182, 180), Color.FromArgb(92, 92, 90), gradAngles[variant]))
                g.FillEllipse(headGrad, headRect);

            // 外圈车削环
            using (var rim = new Pen(Color.FromArgb(66, 66, 64), 1.2f))
                g.DrawEllipse(rim, -radius, -radius, radius * 2f, radius * 2f);

            // 反光面：高光弧与暗部弧位置逐颗错开
            using (var hi = new Pen(Color.FromArgb(150, 236, 236, 232), 1.4f))
                g.DrawArc(hi, -radius * 0.85f, -radius * 0.85f, radius * 1.7f, radius * 1.7f, hiAngles[variant], 60f);
            using (var dim = new Pen(Color.FromArgb(40, 60, 60, 58), 1f))
                g.DrawArc(dim, -radius * 0.8f, -radius * 0.8f, radius * 1.6f, radius * 1.6f, hiAngles[variant] + 160f, 70f);

            // 十字槽（随变体微转角度）
            g.RotateTransform(slotRots[variant]);
            float sw = radius * 0.28f;
            float sl = radius * 1.5f;
            using (var slot = new SolidBrush(Color.FromArgb(50, 50, 48)))
            {
                g.FillRectangle(slot, -sw / 2f, -sl / 2f, sw, sl);
                g.FillRectangle(slot, -sl / 2f, -sw / 2f, sl, sw);
            }
            using (var slotHi = new Pen(Color.FromArgb(60, 150, 150, 146), 1f))
            {
                g.DrawLine(slotHi, -sw / 2f, -sl / 2f, sw / 2f, -sl / 2f);
                g.DrawLine(slotHi, -sl / 2f, -sw / 2f, -sl / 2f, sw / 2f);
            }

            g.Restore(st);

            // 锈边：局部棕红环 + 零星锈点（左下那颗）
            if (rustEdge)
            {
                var rs = g.Save();
                g.TranslateTransform(center.X, center.Y);
                using (var rust = new Pen(Color.FromArgb(150, 138, 70, 38), 1.5f))
                    g.DrawArc(rust, -radius - 0.5f, -radius - 0.5f, radius * 2f + 1f, radius * 2f + 1f, 200f, 140f);
                using (var rustDot = new SolidBrush(Color.FromArgb(150, 120, 60, 34)))
                {
                    g.FillEllipse(rustDot, -radius * 0.5f, radius * 0.55f, 2.2f, 1.6f);
                    g.FillEllipse(rustDot, radius * 0.2f, radius * 0.7f, 1.8f, 1.4f);
                }
                g.Restore(rs);
            }
        }

        // ===================== 点唱机黑胶（PS-F5 竖立造型） =====================

        public static void DrawJukeboxVinylStage(Graphics g, Rectangle bounds, TrackInfo track, TapeGrade grade,
                                                float angleDeg, float armPos, float armLift, bool isPlaying, ThemePalette p)
        {
            if (bounds.Width < 80 || bounds.Height < 100) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var body = new RectangleF(bounds.X + 8f, bounds.Y + 8f, bounds.Width - 16f, bounds.Height - 16f);

            // 外框投影
            var bodyShadow = new RectangleF(body.X + 3f, body.Y + 5f, body.Width, body.Height);
            using (var bsPath = ColorUtil.RoundRect(bodyShadow, 8f))
            using (var bsBrush = new SolidBrush(Color.FromArgb(50, 0, 0, 0)))
                g.FillPath(bsBrush, bsPath);

            // 黑色外框
            using (var framePath = ColorUtil.RoundRect(body, 8f))
            using (var frameGrad = new LinearGradientBrush(body, Color.FromArgb(40, 38, 34), Color.FromArgb(18, 17, 15), 90f))
                g.FillPath(frameGrad, framePath);

            // 胡桃木底座（竖向木纹，提升木质质感）
            var plinth = new RectangleF(body.X + 7f, body.Y + 7f, body.Width - 14f, body.Height - 14f);
            using var plPath = ColorUtil.RoundRect(plinth, 5f);
            using (var plGrad = new LinearGradientBrush(plinth, Color.FromArgb(150, 110, 78), Color.FromArgb(80, 53, 36), 0f))
                g.FillPath(plGrad, plPath);
            // 上下明暗叠层：顶部受光、底部压暗
            using (var vGrad = new LinearGradientBrush(plinth, Color.FromArgb(28, 255, 220, 180), Color.FromArgb(40, 30, 18, 12), 90f))
                g.FillPath(vGrad, plPath);

            var woodClip = g.Save();
            g.SetClip(plPath);

            // 木板明暗条带（宽板交替）
            float plankW = 22f;
            for (int b = 0; plinth.X + b * plankW < plinth.Right; b++)
            {
                var band = new RectangleF(plinth.X + b * plankW, plinth.Y, plankW, plinth.Height);
                using var bandBrush = new SolidBrush(Color.FromArgb(b % 2 == 0 ? 14 : 12, b % 2 == 0 ? 190 : 58, b % 2 == 0 ? 150 : 40, b % 2 == 0 ? 104 : 26));
                g.FillRectangle(bandBrush, band);
            }

            // 竖向板缝（暗缝 + 邻侧亮线）
            for (float sx = plinth.X + plankW; sx < plinth.Right; sx += plankW)
            {
                using (var seam = new Pen(Color.FromArgb(80, 52, 32, 26), 1.3f))
                    g.DrawLine(seam, sx, plinth.Y, sx, plinth.Bottom);
                using (var seamHi = new Pen(Color.FromArgb(30, 200, 160, 110), 0.8f))
                    g.DrawLine(seamHi, sx + 1.6f, plinth.Y, sx + 1.6f, plinth.Bottom);
            }

            // 竖向波浪木纹（深浅三类交错，确定性生成，不随帧抖动）
            int n = Math.Max(14, (int)(plinth.Width / 2.6f));
            for (int i = 0; i < n; i++)
            {
                double h1 = Math.Sin(i * 12.9898) * 43758.5453; double r1 = h1 - Math.Floor(h1);
                double h2 = Math.Sin(i * 78.2330) * 43758.5453; double r2 = h2 - Math.Floor(h2);
                double h3 = Math.Sin(i * 37.7190) * 43758.5453; double r3 = h3 - Math.Floor(h3);
                float x0 = plinth.X + 4f + (float)(i * (plinth.Width - 8f) / n) + (float)(r1 * 3f);
                float amp = 1.4f + (float)(r2 * 2.8f);
                float phase = (float)(r3 * Math.PI * 2.0);
                int cls = i % 3;
                Color col = cls == 0
                    ? Color.FromArgb(34, 184, 142, 100)
                    : cls == 1
                        ? Color.FromArgb(40, 66, 44, 30)
                        : Color.FromArgb(24, 210, 170, 120);
                using var grainPen = new Pen(col, cls == 1 ? 1.2f : 0.8f);
                var pts = new List<PointF>();
                for (float y = plinth.Y - 4f; y <= plinth.Bottom + 4f; y += 8f)
                    pts.Add(new PointF(x0 + (float)Math.Sin(y / 24f + phase) * amp, y));
                g.DrawLines(grainPen, pts.ToArray());
            }

            // 木节（同心椭圆旋涡）
            var knots = new (float fx, float fy, float kr)[]
            {
                (0.24f, 0.30f, 7f), (0.68f, 0.62f, 6f), (0.45f, 0.78f, 5f)
            };
            foreach (var knot in knots)
            {
                float knotX = plinth.X + plinth.Width * knot.fx;
                float knotY = plinth.Y + plinth.Height * knot.fy;
                for (int ring = 0; ring < 3; ring++)
                {
                    float kw = (knot.kr - ring * 2f) * 2f;
                    float kh = (knot.kr * 0.7f - ring * 1.4f) * 2f;
                    using var knotPen = new Pen(Color.FromArgb(36, 66, 44, 32), 1f);
                    g.DrawEllipse(knotPen, knotX - kw / 2f, knotY - kh / 2f, kw, kh);
                }
                using var knotCore = new SolidBrush(Color.FromArgb(46, 60, 40, 30));
                g.FillEllipse(knotCore, knotX - 1.6f, knotY - 1.2f, 3.2f, 2.4f);
            }

            // 四角十字螺丝（避开唱片盘面、右上唱臂支座与右下按钮）
            float sr = 9f;
            DrawCornerScrew(g, new PointF(plinth.X + 16f, plinth.Y + 16f), sr, 0, false);
            DrawCornerScrew(g, new PointF(plinth.X + 16f, plinth.Bottom - 16f), sr, 1, true);
            DrawCornerScrew(g, new PointF(plinth.Right - 16f, plinth.Y + 16f), sr, 2, false);
            DrawCornerScrew(g, new PointF(plinth.Right - 16f, plinth.Bottom - 16f), sr, 3, false);

            g.Restore(woodClip);

            // 上缘受光高光
            using (var plHi = new Pen(Color.FromArgb(90, 255, 235, 200), 1f))
                g.DrawLine(plHi, plinth.X + 5f, plinth.Y + 1f, plinth.Right - 5f, plinth.Y + 1f);

            float D = Math.Min(plinth.Width * 0.90f, plinth.Height * 0.94f);
            var rc = new PointF(plinth.X + plinth.Width * 0.5f, plinth.Y + plinth.Height * 0.5f);
            DrawVinylRecord(g, rc, D / 2f, track, grade, angleDeg, p);

            // 唱臂：右上枢轴 → 唱片落点
            float ap = Math.Max(0f, Math.Min(1f, armPos));
            var pivot = new PointF(plinth.Right - plinth.Width * 0.10f, plinth.Y + plinth.Height * 0.16f);
            float stylusR = D / 2f * (0.92f - 0.55f * ap);
            float sa = (-58f + ap * 18f) * (float)Math.PI / 180f;
            var stylusBase = new PointF(rc.X + (float)Math.Cos(sa) * stylusR,
                                        rc.Y + (float)Math.Sin(sa) * stylusR);
            float lift = Math.Max(0f, Math.Min(1f, armLift));
            var stylus = new PointF(stylusBase.X - 2f * lift, stylusBase.Y - lift * 5f);

            float adx = stylus.X - pivot.X, ady = stylus.Y - pivot.Y;
            float alen = (float)Math.Sqrt(adx * adx + ady * ady);
            float aux = alen > 0 ? adx / alen : 0f, auy = alen > 0 ? ady / alen : 1f;
            float px = -auy, py = aux; // 臂杆垂直方向

            // 沿臂轴定位：s=距枢轴轴向距离，side=垂直方向偏移
            PointF Pt(float s, float side) => new PointF(
                pivot.X + aux * s + px * side, pivot.Y + auy * s + py * side);

            // ① 尾部配重锤（哑光圆柱，枢轴后侧）
            var cwRear = Pt(-20f, 0f);
            using (var cwSh = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
                g.FillEllipse(cwSh, cwRear.X - 7f + 1.5f, cwRear.Y - 7f + 2f, 14f, 14f);
            using (var cwBody = new Pen(Color.FromArgb(52, 50, 46), 13f))
                g.DrawLine(cwBody, cwRear, Pt(-6f, 0f));
            using (var cwEnd = new SolidBrush(Color.FromArgb(44, 42, 39)))
                g.FillEllipse(cwEnd, cwRear.X - 7f, cwRear.Y - 7f, 14f, 14f);

            // ③ 枢轴外壳（圆形金属座 + 侧面刻度盘）
            using (var hubSh = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
                g.FillEllipse(hubSh, pivot.X - 12f + 1.5f, pivot.Y - 12f + 2f, 24f, 24f);
            using (var hubGrad = new LinearGradientBrush(
                new RectangleF(pivot.X - 12f, pivot.Y - 12f, 24f, 24f),
                Color.FromArgb(112, 110, 104), Color.FromArgb(74, 72, 68), 90f))
                g.FillEllipse(hubGrad, pivot.X - 12f, pivot.Y - 12f, 24f, 24f);
            using (var hubInner = new SolidBrush(Color.FromArgb(64, 62, 58)))
                g.FillEllipse(hubInner, pivot.X - 7.5f, pivot.Y - 7.5f, 15f, 15f);
            using (var hubRing = new Pen(Color.FromArgb(120, 150, 146, 138), 1f))
                g.DrawEllipse(hubRing, pivot.X - 12f, pivot.Y - 12f, 24f, 24f);
            // 侧面刻度盘
            var dial = Pt(-1f, -11f);
            using (var dialBody = new SolidBrush(Color.FromArgb(88, 86, 80)))
                g.FillEllipse(dialBody, dial.X - 4f, dial.Y - 4f, 8f, 8f);
            using (var dialFace = new SolidBrush(Color.FromArgb(150, 148, 140)))
                g.FillEllipse(dialFace, dial.X - 2.6f, dial.Y - 2.6f, 5.2f, 5.2f);

            // ④ 抬臂拨杆（外壳左侧弯钩）
            using (var liftLever = new Pen(Color.FromArgb(64, 62, 58), 2.2f))
            {
                g.DrawLine(liftLever, Pt(2f, -4f), Pt(4f, -12f));
                g.DrawArc(liftLever, Pt(4f, -12f).X - 2.5f, Pt(4f, -12f).Y - 2.5f, 5f, 5f, 180f, 90f);
            }

            // ⑥ 右侧小拨杆
            using (var sideLever = new Pen(Color.FromArgb(58, 56, 52), 2.4f))
                g.DrawLine(sideLever, Pt(12f, 0f), Pt(12f, 10f));

            // ⑤ 上轴环 + ⑦ 主臂管（粗壮哑光金属）
            float tubeStart = 8f;
            float tubeEnd = Math.Max(tubeStart, alen - 16f);
            // 臂杆投影
            using (var armSh = new Pen(Color.FromArgb(50, 0, 0, 0), 7.4f))
                g.DrawLine(armSh, Pt(tubeStart, 1.2f), Pt(tubeEnd, 1.2f));
            // 臂管主体
            using (var arm = new Pen(Color.FromArgb(84, 82, 77), 6.4f))
                g.DrawLine(arm, Pt(tubeStart, 0f), Pt(tubeEnd, 0f));
            // 哑光上缘微高光
            using (var armHi = new Pen(Color.FromArgb(48, 132, 130, 124), 1.6f))
                g.DrawLine(armHi, Pt(tubeStart, -1.6f), Pt(tubeEnd, -1.6f));
            // 上轴环
            using (var collar = new Pen(Color.FromArgb(68, 66, 62), 9.2f))
                g.DrawLine(collar, Pt(6f, 0f), Pt(10f, 0f));

            // ⑧ 尾部滚花耦合环
            using (var coupling = new Pen(Color.FromArgb(62, 60, 56), 10f))
                g.DrawLine(coupling, Pt(alen - 18f, 0f), Pt(alen - 12f, 0f));
            for (int rib = 0; rib < 3; rib++)
            {
                float rs = alen - 17f + rib * 2.2f;
                using var ribPen = new Pen(Color.FromArgb(40, 38, 36), 1.2f);
                g.DrawLine(ribPen, Pt(rs, -4.2f), Pt(rs, 4.2f));
            }

            // ⑨ 唱头壳（折角块）+ 唱针尖
            var headQuad = new[]
            {
                Pt(alen - 14f, -4.5f),
                Pt(alen - 14f, 4.5f),
                Pt(alen - 1f, 5.5f),
                Pt(alen - 2f, -2.5f),
            };
            using (var headSh = new SolidBrush(Color.FromArgb(35, 0, 0, 0)))
            {
                var headShQuad = new PointF[headQuad.Length];
                for (int i = 0; i < headQuad.Length; i++) headShQuad[i] = new PointF(headQuad[i].X + 1.5f, headQuad[i].Y + 2f);
                g.FillPolygon(headSh, headShQuad);
            }
            using (var head = new SolidBrush(Color.FromArgb(48, 46, 43)))
                g.FillPolygon(head, headQuad);
            using (var headHi = new Pen(Color.FromArgb(40, 130, 128, 122), 1f))
                g.DrawLine(headHi, headQuad[0], headQuad[3]);
            var tip = Pt(alen, 5f);
            using (var tipDot = new SolidBrush(Color.FromArgb(120, 118, 110)))
                g.FillEllipse(tipDot, tip.X - 1.8f, tip.Y - 1.8f, 3.6f, 3.6f);

            // 右下旋钮 + 开关（凸起）
            float kx = plinth.Right - plinth.Width * 0.16f;
            float ky = plinth.Bottom - 16f;
            using (var knobSh = new SolidBrush(Color.FromArgb(35, 0, 0, 0)))
                g.FillEllipse(knobSh, kx - 6f + 1f, ky - 6f + 1.5f, 12f, 12f);
            using (var knob = new SolidBrush(Color.FromArgb(44, 42, 38)))
                g.FillEllipse(knob, kx - 6f, ky - 6f, 12f, 12f);
            using (var knobHi = new Pen(Color.FromArgb(60, 255, 255, 255), 1f))
                g.DrawArc(knobHi, kx - 6f, ky - 6f, 12f, 12f, 180f, 90f);
            using (var sw = new SolidBrush(Color.FromArgb(52, 50, 46)))
                g.FillRectangle(sw, kx + 14f, ky - 4f, 8f, 8f);
        }

        private static void DrawVinylRecord(Graphics g, PointF c, float r, TrackInfo track, TapeGrade grade, float angleDeg, ThemePalette p)
        {
            Color baseCol, baseLight, grooveCol, labelCol, labelRimCol, titleCol, artCol;
            switch (grade)
            {
                case TapeGrade.HiResMetallic:
                    baseCol = Color.FromArgb(30, 27, 24); baseLight = Color.FromArgb(54, 48, 40);
                    grooveCol = Color.FromArgb(26, 255, 255, 255); labelCol = Color.FromArgb(196, 142, 58);
                    labelRimCol = Color.FromArgb(120, 86, 30); titleCol = Color.FromArgb(255, 244, 214);
                    artCol = Color.FromArgb(228, 206, 160);
                    break;
                case TapeGrade.CdUcx:
                    baseCol = Color.FromArgb(38, 37, 36); baseLight = Color.FromArgb(64, 62, 60);
                    grooveCol = Color.FromArgb(22, 255, 255, 255); labelCol = Color.FromArgb(150, 154, 160);
                    labelRimCol = Color.FromArgb(70, 72, 76); titleCol = Color.FromArgb(245, 245, 245);
                    artCol = Color.FromArgb(190, 192, 196);
                    break;
                default:
                    baseCol = Color.FromArgb(243, 240, 233); baseLight = Color.FromArgb(252, 249, 242);
                    grooveCol = Color.FromArgb(34, 200, 190, 175); labelCol = Color.FromArgb(216, 211, 196);
                    labelRimCol = Color.FromArgb(120, 110, 92); titleCol = Color.FromArgb(58, 54, 48);
                    artCol = Color.FromArgb(96, 92, 84);
                    break;
            }

            // 唱片投影
            using (var sh = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
                g.FillEllipse(sh, c.X - r + 2f, c.Y - r + 3f, r * 2f, r * 2f);
            using (var baseBrush = new LinearGradientBrush(
                new RectangleF(c.X - r, c.Y - r, r * 2f, r * 2f), baseLight, baseCol, 120f))
                g.FillEllipse(baseBrush, c.X - r, c.Y - r, r * 2f, r * 2f);

            // —— 唱片整体真旋转 ——
            var st = g.Save();
            g.TranslateTransform(c.X, c.Y);
            g.RotateTransform(angleDeg);
            g.TranslateTransform(-c.X, -c.Y);

            using (var streak = new Pen(grooveCol, 1f))
                for (float rad = r * 0.32f; rad < r * 0.95f; rad += Math.Max(4f, r * 0.06f))
                    g.DrawEllipse(streak, c.X - rad, c.Y - rad, rad * 2f, rad * 2f);

            // 中心厂牌（放大，容纳封面 + 歌名 + 歌手）
            float lr = r * 0.30f;
            using (var label = new SolidBrush(labelCol))
                g.FillEllipse(label, c.X - lr, c.Y - lr, lr * 2f, lr * 2f);
            using (var labelRim = new Pen(labelRimCol, 1f))
                g.DrawEllipse(labelRim, c.X - lr, c.Y - lr, lr * 2f, lr * 2f);

            // 封面小方片（厂牌最上）
            if (track != null && track.CoverImage != null)
            {
                float sq = lr * 0.52f;
                try
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(track.CoverImage, new RectangleF(c.X - sq / 2f, c.Y - lr * 0.60f - sq / 2f, sq, sq));
                }
                catch { }
            }

            // 厂牌内歌名（上半，避开中心轴孔）+ 歌手（下半）
            if (track != null)
            {
                using var sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                };
                float tSize = Math.Max(5.5f, r * 0.072f);
                using (var fTitle = new Font("Microsoft YaHei UI", tSize, FontStyle.Bold))
                using (var bTitle = new SolidBrush(titleCol))
                    g.DrawString(track.DisplayTitle, fTitle, bTitle,
                        new RectangleF(c.X - lr * 0.88f, c.Y - lr * 0.10f, lr * 1.76f, lr * 0.34f), sf);
                using (var fArt = new Font("Microsoft YaHei UI", tSize * 0.8f, FontStyle.Regular))
                using (var bArt = new SolidBrush(artCol))
                    g.DrawString(track.DisplayArtist, fArt, bArt,
                        new RectangleF(c.X - lr * 0.88f, c.Y + lr * 0.50f, lr * 1.76f, lr * 0.30f), sf);
            }

            // 随角度微光弧
            using (var sheen = new Pen(Color.FromArgb(46, 255, 255, 255), 1.3f))
                g.DrawArc(sheen, c.X - r + 3f, c.Y - r + 3f, r * 2f - 6f, r * 2f - 6f, 200f, 55f);

            g.Restore(st);

            // 外缘 + 中心轴孔
            using (var outer = new Pen(Color.FromArgb(60, 0, 0, 0), 1.2f))
                g.DrawEllipse(outer, c.X - r, c.Y - r, r * 2f, r * 2f);
            float hr = Math.Max(2.5f, r * 0.05f);
            using (var hole = new SolidBrush(p.WindowBg))
                g.FillEllipse(hole, c.X - hr, c.Y - hr, hr * 2f, hr * 2f);
        }
    }

    public sealed class CassetteReelControl : Control
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float AngleDeg { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float PackRadiusRatio { get; set; } = 0.88f;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float HubRadiusRatio { get; set; } = 0.72f;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsDarkTheme { get; set; } = true;

        public CassetteReelControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(34, 34, 32);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float cx = Width / 2f;
            float cy = Height / 2f;
            float maxR = Math.Min(Width, Height) * 0.46f;
            if (maxR < 5f) return;

            float hubR = Math.Min(maxR * 0.78f, Math.Max(3f, maxR * Math.Min(0.88f, HubRadiusRatio)));
            SkeuomorphicRenderer.DrawCassetteReel(g, new PointF(cx, cy), AngleDeg, PackRadiusRatio, IsDarkTheme, hubR, maxR);
        }
    }

    public class TrackInfo
    {
        public string FilePath;
        public string Title, Artist, Album;
        public byte[] CoverBytes;
        public Image CoverImage;

        public int SampleRate;
        public int Channels;
        public int BitsPerSample;

        public int SourceSampleRate;
        public int SourceChannels;
        public int SourceBitsPerSample;
        /// <summary>源文件平均码率（kbps）；0 表示未知，不参与分级升档判断。</summary>
        public int SourceBitrateKbps;

        public float AppliedGain = 1f;

        public bool IsHiRes =>
            SkeuomorphicRenderer.ResolveTapeGrade(this) == TapeGrade.HiResMetallic;

        public string Extension => Path.GetExtension(FilePath ?? "").ToLowerInvariant();
        public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Path.GetFileNameWithoutExtension(FilePath) : Title;
        public string DisplayArtist => string.IsNullOrWhiteSpace(Artist) ? I18n.UnknownArtist() : Artist;

        public void DisposeCover()
        {
            var img = CoverImage;
            CoverImage = null;
            if (img != null)
            {
                try { img.Dispose(); } catch { }
            }
        }
    }

    public sealed class NegotiatedAudioFormat
    {
        public Guid Subtype { get; set; }
        public int BitsPerSample { get; set; }
        public int SampleRate { get; set; }
        public int Channels { get; set; }

        public NegotiatedAudioFormat Clone() => new NegotiatedAudioFormat
        {
            Subtype = Subtype,
            BitsPerSample = BitsPerSample,
            SampleRate = SampleRate,
            Channels = Channels
        };
    }

    public static class MetadataReader
    {
        private static Encoding _gbkEncoding;

        private static Encoding GetGbkEncoding()
        {
            if (_gbkEncoding != null) return _gbkEncoding;
            try { _gbkEncoding = Encoding.GetEncoding(936); }
            catch { _gbkEncoding = Encoding.UTF8; }
            return _gbkEncoding;
        }

        private static bool TryUtf8(byte[] bytes, int offset, int count, out string result)
        {
            result = null;
            if (bytes == null || count <= 0 || offset < 0 || offset + count > bytes.Length) return false;
            try
            {
                var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                result = utf8Strict.GetString(bytes, offset, count);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string DecodeId3Latin(byte[] bytes, int offset, int count)
        {
            if (bytes == null || count <= 0 || offset < 0 || offset + count > bytes.Length) return null;
            if (TryUtf8(bytes, offset, count, out string utf8Str))
                return utf8Str;
            try
            {
                string gbkStr = GetGbkEncoding().GetString(bytes, offset, count);
                if (!string.IsNullOrEmpty(gbkStr))
                    return gbkStr;
            }
            catch { }
            try { return Encoding.GetEncoding(28591).GetString(bytes, offset, count); }
            catch { return Encoding.UTF8.GetString(bytes, offset, count); }
        }

        public static TrackInfo Read(string path)
        {
            var t = new TrackInfo { FilePath = path, Title = Path.GetFileNameWithoutExtension(path) };
            try
            {
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".mp3":  ReadId3v2(path, t); break;
                    case ".flac": ReadFlacMeta(path, t); break;
                    case ".wav":  ReadWavInfo(path, t); break;
                    case ".m4a":
                    case ".mp4":
                    case ".aac":  ReadMp4Meta(path, t); break;
                }
            }
            catch { }

            if (string.IsNullOrWhiteSpace(t.Title))
                t.Title = Path.GetFileNameWithoutExtension(path);
            return t;
        }

        public static Image DecodeImage(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using var ms = new MemoryStream(bytes, 0, bytes.Length, false);
                using var tmp = Image.FromStream(ms, false, false);
                return new Bitmap(tmp);
            }
            catch { return null; }
        }

        private static void ReadMp4Meta(string path, TrackInfo t)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            ScanMp4Atoms(fs, 0, fs.Length, t);
        }

        private static void ScanMp4Atoms(FileStream fs, long start, long end, TrackInfo t)
        {
            var hdr = new byte[8];
            fs.Position = start;

            while (fs.Position + 8 <= end)
            {
                long atomStart = fs.Position;
                if (fs.Read(hdr, 0, 8) < 8) break;

                long size = ((long)hdr[0] << 24) | ((long)hdr[1] << 16) | ((long)hdr[2] << 8) | hdr[3];
                string type = Encoding.ASCII.GetString(hdr, 4, 4);
                int headerSize = 8;

                if (size == 1)
                {
                    if (fs.Position + 8 > end) break;
                    var ext = new byte[8];
                    if (fs.Read(ext, 0, 8) < 8) break;
                    size = ((long)ext[0] << 56) | ((long)ext[1] << 48) | ((long)ext[2] << 40) | ((long)ext[3] << 32)
                         | ((long)ext[4] << 24) | ((long)ext[5] << 16) | ((long)ext[6] << 8) | ext[7];
                    headerSize = 16;
                }
                else if (size == 0)
                {
                    size = end - atomStart;
                }

                if (size < headerSize || atomStart + size > end) break;
                long payloadStart = atomStart + headerSize;
                long payloadEnd = atomStart + size;

                if (type == "moov" || type == "udta" || type == "meta" || type == "ilst")
                {
                    long childStart = payloadStart;
                    if (type == "meta" && payloadStart + 4 <= payloadEnd)
                        childStart += 4;
                    long savedPos = fs.Position;
                    ScanMp4Atoms(fs, childStart, payloadEnd, t);
                    fs.Position = savedPos;
                }
                else if (type == "\u00A9nam" || type == "\u00A9ART" || type == "\u00A9alb" || type == "covr")
                {
                    long len = payloadEnd - payloadStart;
                    if (len > 0 && len <= 16 * 1024 * 1024)
                    {
                        var data = new byte[(int)len];
                        int got = fs.Read(data, 0, data.Length);
                        if (got == data.Length)
                            ParseMp4ItemData(type, data, t);
                    }
                }

                fs.Position = payloadEnd;
            }
        }

        private static void ParseMp4ItemData(string itemType, byte[] raw, TrackInfo t)
        {
            int p = 0;
            while (p + 8 <= raw.Length)
            {
                int boxSize = (raw[p] << 24) | (raw[p + 1] << 16) | (raw[p + 2] << 8) | raw[p + 3];
                string boxType = Encoding.ASCII.GetString(raw, p + 4, 4);
                if (boxSize < 8 || p + boxSize > raw.Length) break;

                if (boxType == "data" && boxSize >= 16)
                {
                    int valStart = p + 16;
                    int valLen = boxSize - 16;
                    if (valLen > 0)
                    {
                        if (itemType == "covr" && t.CoverBytes == null)
                        {
                            var imgBuf = new byte[valLen];
                            Buffer.BlockCopy(raw, valStart, imgBuf, 0, valLen);
                            t.CoverBytes = imgBuf;
                        }
                        else
                        {
                            string str = Encoding.UTF8.GetString(raw, valStart, valLen).TrimEnd('\0', ' ');
                            if (!string.IsNullOrWhiteSpace(str))
                            {
                                if (itemType == "\u00A9nam") t.Title = str;
                                else if (itemType == "\u00A9ART") t.Artist = str;
                                else if (itemType == "\u00A9alb") t.Album = str;
                            }
                        }
                    }
                }
                p += boxSize;
            }
        }

        private static void ReadId3v2(string path, TrackInfo t)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var head = new byte[10];
            if (fs.Read(head, 0, 10) < 10) return;
            if (head[0] != 'I' || head[1] != 'D' || head[2] != '3') return;

            int major = head[3];
            if (major < 2 || major > 4) return;
            bool hasExt = (head[5] & 0x40) != 0;
            int tagSize = ((head[6] & 0x7f) << 21) | ((head[7] & 0x7f) << 14)
                        | ((head[8] & 0x7f) << 7) | (head[9] & 0x7f);
            if (tagSize <= 0 || tagSize > 64 * 1024 * 1024) return;

            var body = new byte[tagSize];
            int read = 0;
            while (read < tagSize)
            {
                int n = fs.Read(body, read, tagSize - read);
                if (n <= 0) break;
                read += n;
            }

            int pos = 0;
            if (hasExt)
            {
                if (major == 3 && read >= 4)
                    pos = 4 + ((body[0] << 24) | (body[1] << 16) | (body[2] << 8) | body[3]);
                else if (major == 4 && read >= 4)
                    pos = ((body[0] & 0x7f) << 21) | ((body[1] & 0x7f) << 14)
                        | ((body[2] & 0x7f) << 7) | (body[3] & 0x7f);
            }

            int idLen = major == 2 ? 3 : 4;
            int hdrLen = major == 2 ? 6 : 10;

            while (pos >= 0 && pos + hdrLen <= read)
            {
                if (body[pos] == 0) break;
                string id = Encoding.ASCII.GetString(body, pos, idLen);
                if (id.Length < idLen || !IsFrameId(id)) break;

                int fsize;
                if (major == 2) fsize = (body[pos + 3] << 16) | (body[pos + 4] << 8) | body[pos + 5];
                else if (major == 3) fsize = (body[pos + 4] << 24) | (body[pos + 5] << 16) | (body[pos + 6] << 8) | body[pos + 7];
                else fsize = ((body[pos + 4] & 0x7f) << 21) | ((body[pos + 5] & 0x7f) << 14)
                           | ((body[pos + 6] & 0x7f) << 7) | (body[pos + 7] & 0x7f);

                int dataStart = pos + hdrLen;
                if (fsize <= 0 || dataStart + fsize > read) break;

                string key = id.TrimEnd('\0');
                if (key == "TIT2" || key == "TT2") t.Title = ReadId3Text(body, dataStart, fsize);
                else if (key == "TPE1" || key == "TP1") t.Artist = ReadId3Text(body, dataStart, fsize);
                else if (key == "TALB" || key == "TAL") t.Album  = ReadId3Text(body, dataStart, fsize);
                else if (key == "APIC" || key == "PIC")
                    t.CoverBytes = ReadId3Picture(body, dataStart, fsize, major == 2);

                pos = dataStart + fsize;
            }
        }

        private static bool IsFrameId(string id)
        {
            foreach (char c in id) if (!char.IsLetterOrDigit(c)) return false;
            return true;
        }

        private static string ReadId3Text(byte[] d, int off, int len)
        {
            if (len <= 1 || off < 0 || off + len > d.Length) return null;
            byte enc = d[off];
            int start = off + 1;
            int n = len - (start - off);
            if (n <= 0) return null;

            string s;
            switch (enc)
            {
                case 0:
                    s = DecodeId3Latin(d, start, n);
                    break;
                case 1:
                    {
                        Encoding e = Encoding.Unicode;
                        if (n >= 2 && d[start] == 0xFF && d[start + 1] == 0xFE) { start += 2; n -= 2; }
                        else if (n >= 2 && d[start] == 0xFE && d[start + 1] == 0xFF) { e = Encoding.BigEndianUnicode; start += 2; n -= 2; }
                        s = n > 0 ? e.GetString(d, start, n) : null;
                        break;
                    }
                case 2:
                    s = Encoding.BigEndianUnicode.GetString(d, start, n);
                    break;
                default:
                    s = Encoding.UTF8.GetString(d, start, n);
                    break;
            }

            if (s == null) return null;
            s = s.TrimEnd('\0', ' ');
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        private static byte[] ReadId3Picture(byte[] d, int off, int len, bool isV22)
        {
            if (len <= 4 || off < 0 || off + len > d.Length) return null;
            byte enc = d[off];
            int p = off + 1, end = off + len;

            if (isV22) p += 3;
            else
            {
                while (p < end && d[p] != 0) p++;
                p++;
            }

            if (p >= end) return null;
            p++;

            if (enc == 1 || enc == 2)
            {
                while (p + 1 < end && !(d[p] == 0 && d[p + 1] == 0)) p += 2;
                p += 2;
            }
            else
            {
                while (p < end && d[p] != 0) p++;
                p++;
            }

            if (p >= end) return null;
            int size = end - p;
            if (size <= 0) return null;

            var buf = new byte[size];
            Buffer.BlockCopy(d, p, buf, 0, size);
            return buf;
        }

        private static void ReadFlacMeta(string path, TrackInfo t)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var magic = new byte[4];
            if (fs.Read(magic, 0, 4) < 4) return;
            if (magic[0] != 'f' || magic[1] != 'L' || magic[2] != 'a' || magic[3] != 'C') return;

            var hdr = new byte[4];
            while (true)
            {
                if (fs.Read(hdr, 0, 4) < 4) break;
                bool last = (hdr[0] & 0x80) != 0;
                int type = hdr[0] & 0x7f;
                int size = (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];
                if (size < 0 || size > 32 * 1024 * 1024) break;

                var body = new byte[size];
                int got = 0;
                while (got < size)
                {
                    int n = fs.Read(body, got, size - got);
                    if (n <= 0) break;
                    got += n;
                }
                if (got < size) break;

                if (type == 0) ParseFlacStreamInfo(body, t);
                else if (type == 4) ParseVorbisComment(body, t);
                else if (type == 6) ParseFlacPicture(body, t);

                if (last) break;
            }
        }

        private static void ParseFlacStreamInfo(byte[] d, TrackInfo t)
        {
            if (d == null || d.Length < 18) return;
            int sr = (d[10] << 12) | (d[11] << 4) | ((d[12] >> 4) & 0x0F);
            int ch = ((d[12] >> 1) & 0x07) + 1;
            int bps = (((d[12] & 0x01) << 4) | ((d[13] >> 4) & 0x0F)) + 1;
            if (sr > 0) t.SourceSampleRate = sr;
            if (ch > 0) t.SourceChannels = ch;
            if (bps > 0) t.SourceBitsPerSample = bps;
        }

        private static void ParseVorbisComment(byte[] d, TrackInfo t)
        {
            try
            {
                if (d.Length < 8) return;
                int p = 0;
                int vendorLen = BitConverter.ToInt32(d, p); p += 4;
                if (vendorLen < 0 || p + vendorLen > d.Length) return;
                p += vendorLen;
                if (p + 4 > d.Length) return;
                int count = BitConverter.ToInt32(d, p); p += 4;
                if (count < 0 || count > 100000) return;

                for (int i = 0; i < count && p + 4 <= d.Length; i++)
                {
                    int len = BitConverter.ToInt32(d, p); p += 4;
                    if (len < 0 || p + len > d.Length) return;
                    string entry = Encoding.UTF8.GetString(d, p, len);
                    p += len;
                    int eq = entry.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = entry.Substring(0, eq).ToUpperInvariant();
                    string val = entry.Substring(eq + 1).Trim();
                    if (val.Length == 0) continue;
                    if (key == "TITLE"  && string.IsNullOrWhiteSpace(t.Title))  t.Title  = val;
                    else if (key == "ARTIST" && string.IsNullOrWhiteSpace(t.Artist)) t.Artist = val;
                    else if (key == "ALBUM"  && string.IsNullOrWhiteSpace(t.Album))  t.Album  = val;
                }
            }
            catch { }
        }

        private static void ParseFlacPicture(byte[] d, TrackInfo t)
        {
            try
            {
                if (d.Length < 32) return;
                int p = 0;
                int picType = (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3]; p += 4;
                int mimeLen = (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3]; p += 4;
                if (mimeLen < 0 || p + mimeLen > d.Length) return;
                p += mimeLen;
                if (p + 4 > d.Length) return;
                int descLen = (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3]; p += 4;
                if (descLen < 0 || p + descLen > d.Length) return;
                p += descLen + 16;
                if (p + 4 > d.Length) return;
                int dataLen = (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3]; p += 4;
                if (dataLen <= 0 || p + dataLen > d.Length) return;

                if (t.CoverBytes == null || picType == 3)
                {
                    var buf = new byte[dataLen];
                    Buffer.BlockCopy(d, p, buf, 0, dataLen);
                    t.CoverBytes = buf;
                }
            }
            catch { }
        }

        private static void ReadWavInfo(string path, TrackInfo t)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[12];
            if (fs.Read(buf, 0, 12) < 12) return;
            if (Encoding.ASCII.GetString(buf, 0, 4) != "RIFF") return;
            if (Encoding.ASCII.GetString(buf, 8, 4) != "WAVE") return;

            var chunk = new byte[8];
            while (fs.Position + 8 <= fs.Length)
            {
                if (fs.Read(chunk, 0, 8) < 8) break;
                string id = Encoding.ASCII.GetString(chunk, 0, 4);
                uint rawSize = BitConverter.ToUInt32(chunk, 4);
                if (rawSize > (uint)(fs.Length - fs.Position)) break;
                int size = (int)rawSize;
                long padded = (long)size + (size & 1);
                long chunkEnd = fs.Position + padded;
                if (chunkEnd > fs.Length) break;

                if (id == "fmt " && size >= 16)
                {
                    var fmtBuf = new byte[Math.Min(size, 40)];
                    int fmtGot = fs.Read(fmtBuf, 0, fmtBuf.Length);
                    if (fmtGot >= 16)
                    {
                        ushort wFormatTag = BitConverter.ToUInt16(fmtBuf, 0);
                        int ch = BitConverter.ToUInt16(fmtBuf, 2);
                        int sr = BitConverter.ToInt32(fmtBuf, 4);
                        int bps = BitConverter.ToUInt16(fmtBuf, 14);
                        if (wFormatTag == 0xFFFE && fmtGot >= 26)
                            bps = BitConverter.ToUInt16(fmtBuf, 24);
                        if (sr > 0) t.SourceSampleRate = sr;
                        if (ch > 0) t.SourceChannels = ch;
                        if (bps > 0) t.SourceBitsPerSample = bps;
                    }
                }
                else if (id == "LIST" && size > 4)
                {
                    int toRead = Math.Min(size, 1 << 20);
                    var list = new byte[toRead];
                    int got = fs.Read(list, 0, toRead);
                    if (got >= 12 && Encoding.ASCII.GetString(list, 0, 4) == "INFO")
                    {
                        int p = 4;
                        while (p + 8 <= got)
                        {
                            string sub = Encoding.ASCII.GetString(list, p, 4);
                            uint subRaw = BitConverter.ToUInt32(list, p + 4);
                            p += 8;
                            if (subRaw > (uint)(got - p)) break;
                            int subSize = (int)subRaw;
                            string val = DecodeId3Latin(list, p, subSize)?.TrimEnd('\0', ' ');
                            if (!string.IsNullOrWhiteSpace(val))
                            {
                                if (sub == "INAM") t.Title = val;
                                else if (sub == "IART") t.Artist = val;
                            }
                            p += subSize + (subSize & 1);
                        }
                    }
                }

                fs.Position = chunkEnd;
            }
        }
    }

    public class LibraryManager
    {
        public List<TrackInfo> Tracks { get; } = new List<TrackInfo>();
        public string LastFolder { get; set; }
        public bool IncludeSubdirectories { get; set; } = true;

        private static readonly HashSet<string> Supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".flac", ".m4a", ".aac", ".wma" };

        public static bool IsSupported(string path) =>
            Supported.Contains(Path.GetExtension(path) ?? "");

        public List<TrackInfo> ScanFolder(string folder, IProgress<int> progress = null)
        {
            var results = new List<TrackInfo>();
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return results;
            LastFolder = folder;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*.*",
                    IncludeSubdirectories ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
            }
            catch { return results; }

            int n = 0;
            foreach (var f in files)
            {
                if (!IsSupported(f)) continue;
                try { results.Add(MetadataReader.Read(f)); } catch { }
                n++;
                if ((n & 7) == 0) progress?.Report(n);
            }
            progress?.Report(n);

            results.Sort((a, b) => string.Compare(
                Path.GetFileName(a.FilePath), Path.GetFileName(b.FilePath),
                StringComparison.OrdinalIgnoreCase));

            Tracks.Clear();
            Tracks.AddRange(results);
            return results;
        }
    }

    public class AudioNormalizer
    {
        public double TargetRms { get; set; } = 0.14;
        public float MaxGain { get; set; } = 4.0f;
        public bool Enabled { get; set; } = true;

        public float ComputeGain(short[] pcm)
        {
            if (pcm == null || pcm.Length == 0) return 1f;
            double sum = 0;
            int step = pcm.Length > 2_000_000 ? 3 : 1;
            int count = 0;
            for (int i = 0; i < pcm.Length; i += step)
            {
                double v = pcm[i] / 32768.0;
                sum += v * v;
                count++;
            }
            if (count == 0) return 1f;
            double rms = Math.Sqrt(sum / count);
            if (rms < 1e-5) return 1f;

            float gain = (float)(TargetRms / rms);
            return Math.Max(0.25f, Math.Min(gain, MaxGain));
        }

        public void Apply(short[] pcm, float gain)
        {
            if (pcm == null || Math.Abs(gain - 1f) < 0.005f) return;

            const double kneeStart = 28000.0;
            const double maxVal = 32767.0;
            const double headroom = maxVal - kneeStart;

            for (int i = 0; i < pcm.Length; i++)
            {
                double v = pcm[i] * (double)gain;
                double abs = Math.Abs(v);
                if (abs > kneeStart)
                {
                    double over = abs - kneeStart;
                    double compressed = kneeStart + headroom * (over / (over + headroom));
                    v = v >= 0 ? compressed : -compressed;
                }
                if (v > 32767.0) v = 32767.0;
                else if (v < -32768.0) v = -32768.0;
                pcm[i] = (short)v;
            }
        }
    }

    internal static class MfRuntime
    {
        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFStartup(int version, int dwFlags);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFShutdown();

        private const int MF_VERSION = 0x00020070;
        private static bool _started;

        public static void Start()
        {
            if (_started) return;
            int hr = MFStartup(MF_VERSION, 0);
            if (hr < 0) throw new InvalidOperationException("MFStartup 失败: 0x" + hr.ToString("X8"));
            _started = true;
        }

        public static void Shutdown()
        {
            if (!_started) return;
            try { MFShutdown(); } catch { }
            _started = false;
        }
    }

    public sealed class MfPcmDecoder : IDisposable
    {
        private const int MF_SOURCE_READER_ALL_STREAMS              = unchecked((int)0xFFFFFFFE);
        private const int MF_SOURCE_READER_FIRST_AUDIO_STREAM       = unchecked((int)0xFFFFFFFD);
        private const int MF_SOURCE_READER_MEDIASOURCE              = unchecked((int)0xFFFFFFFF);
        private const int MF_SOURCE_READERF_ERROR                   = 0x00000001;
        private const int MF_SOURCE_READERF_ENDOFSTREAM             = 0x00000002;
        private const int MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED = 0x00000020;

        private const ushort VT_UI8 = 21;
        private const ushort VT_I8 = 20;

        private static Guid MFMediaType_Audio    = new Guid("73647561-0000-0010-8000-00AA00389B71");
        private static Guid MFAudioFormat_PCM    = new Guid("00000001-0000-0010-8000-00AA00389B71");
        private static Guid MFAudioFormat_Float  = new Guid("00000003-0000-0010-8000-00AA00389B71");
        private static Guid MF_MT_MAJOR_TYPE     = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static Guid MF_MT_SUBTYPE        = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static Guid MF_MT_AUDIO_NUM_CHANNELS       = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        private static Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        private static Guid MF_MT_AUDIO_BITS_PER_SAMPLE    = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        private static Guid MF_MT_AUDIO_AVG_BYTES_PER_SEC  = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        private static Guid MF_PD_DURATION                 = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

        [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int MFCreateSourceReaderFromURL(
            string pwszURL, IntPtr pAttributes, out IMFSourceReader ppSourceReader);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int PropVariantClear(IntPtr pvar);

        [ComImport, Guid("70AE66F2-C809-4E4F-8915-BDCB406B7993"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFSourceReader
        {
            [PreserveSig] int GetStreamSelection(int dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected);
            [PreserveSig] int SetStreamSelection(int dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] bool fSelected);
            [PreserveSig] int GetNativeMediaType(int dwStreamIndex, int dwMediaTypeIndex, out IMFMediaType ppMediaType);
            [PreserveSig] int GetCurrentMediaType(int dwStreamIndex, out IMFMediaType ppMediaType);
            [PreserveSig] int SetCurrentMediaType(int dwStreamIndex, IntPtr pdwReserved, IMFMediaType pMediaType);
            [PreserveSig] int SetCurrentPosition(ref Guid guidTimeFormat, IntPtr varPosition);
            [PreserveSig] int ReadSample(int dwStreamIndex, int dwControlFlags,
                                         out int pdwActualStreamIndex, out int pdwStreamFlags,
                                         out long pllTimestamp, out IntPtr ppSample);
            [PreserveSig] int Flush(int dwStreamIndex);
            [PreserveSig] int GetServiceForStream(int dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
            [PreserveSig] int GetPresentationAttribute(int dwStreamIndex, ref Guid guidAttribute, IntPtr pvarAttribute);
        }

        [ComImport, Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFAttributes
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr pValue, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
            [PreserveSig] int Compare([MarshalAs(UnmanagedType.Interface)] IMFAttributes pTheirs, int matchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out int punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out long punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out int pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, int cchBufSize, IntPtr pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out int pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out int pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBlob, int cbBufSize, IntPtr pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out int pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, int unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, long unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] int SetBlob(ref Guid guidKey, byte[] pBuf, int cbBufSize);
            [PreserveSig] int SetUnknown(ref Guid guidKey, IntPtr pUnknown);
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount(out int pcItems);
            [PreserveSig] int GetItemByIndex(int unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] int CopyAllItems([MarshalAs(UnmanagedType.Interface)] IMFAttributes pDest);
        }

        [ComImport, Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaType : IMFAttributes
        {
        }

        [ComImport, Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFSample
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr pValue, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
            [PreserveSig] int Compare([MarshalAs(UnmanagedType.Interface)] IMFAttributes pTheirs, int matchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out int punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out long punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out int pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, int cchBufSize, IntPtr pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out int pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out int pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBlob, int cbBufSize, IntPtr pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out int pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, int unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, long unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] int SetBlob(ref Guid guidKey, byte[] pBuf, int cbBufSize);
            [PreserveSig] int SetUnknown(ref Guid guidKey, IntPtr pUnknown);
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount(out int pcItems);
            [PreserveSig] int GetItemByIndex(int unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] int CopyAllItems([MarshalAs(UnmanagedType.Interface)] IMFAttributes pDest);

            [PreserveSig] int GetSampleFlags(out int pdwSampleFlags);
            [PreserveSig] int SetSampleFlags(int dwSampleFlags);
            [PreserveSig] int GetSampleTime(out long phnsSampleTime);
            [PreserveSig] int SetSampleTime(long hnsSampleTime);
            [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
            [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
            [PreserveSig] int GetBufferCount(out int pdwBufferCount);
            [PreserveSig] int GetBufferByIndex(int dwIndex, out IntPtr ppBuffer);
            [PreserveSig] int ConvertToContiguousBuffer(out IntPtr ppBuffer);
            [PreserveSig] int AddBuffer(IntPtr pBuffer);
            [PreserveSig] int RemoveBufferByIndex(int dwIndex);
            [PreserveSig] int RemoveAllBuffers();
            [PreserveSig] int GetTotalLength(out int pcbTotalLength);
            [PreserveSig] int CopyToBuffer(IntPtr pBuffer);
        }

        [ComImport, Guid("045FA593-8799-42B8-BC8D-8968C6453507"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr ppbBuffer, out int pcbMaxLength, out int pcbCurrentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out int pcbCurrentLength);
            [PreserveSig] int SetCurrentLength(int cbCurrentLength);
            [PreserveSig] int GetMaxLength(out int pcbMaxLength);
        }

        private IMFSourceReader _reader;
        private Guid _actualSubtype = MFAudioFormat_PCM;
        private int _actualBits = 16;
        private int _rawStreamChannels = 2;
        private int _targetOutputChannels = 0;

        private byte[] _rawSampleCarry = new byte[64];
        private int _rawSampleCarryLen;

        private short[] _rawFrameCarry = new short[64];
        private int _rawFrameCarrySamples;

        private short[] _pendingOutSamples = new short[8192];
        private int _pendingOutOffset;
        private int _pendingOutCount;

        private byte[] _streamByteScratch = Array.Empty<byte>();
        private short[] _rawSampleScratch = Array.Empty<short>();

        public int SampleRate { get; private set; }
        public int RawChannels => _rawStreamChannels;
        public int Channels => _targetOutputChannels > 0 ? _targetOutputChannels : _rawStreamChannels;
        public int BitsPerSample => _actualBits;

        public int SourceSampleRate { get; private set; }
        public int SourceChannels { get; private set; }
        public int SourceBitsPerSample { get; private set; }
        public int SourceBitrateKbps { get; private set; }
        public long DurationMs { get; private set; }

        private NegotiatedAudioFormat _cachedNegotiatedFormat;

        public NegotiatedAudioFormat NegotiatedFormat =>
            _cachedNegotiatedFormat ??= new NegotiatedAudioFormat
            {
                Subtype = _actualSubtype,
                BitsPerSample = _actualBits,
                SampleRate = SampleRate,
                Channels = _rawStreamChannels
            };

        public void Open(string path, NegotiatedAudioFormat forcedFormat = null, int? forcedOutputChannels = null)
        {
            Close();
            if (!File.Exists(path)) throw new FileNotFoundException("找不到音频文件", path);

            string url = Path.GetFullPath(path);
            int hr = MFCreateSourceReaderFromURL(url, IntPtr.Zero, out _reader);
            if (hr < 0 || _reader == null)
                throw new IOException("MF 无法打开文件: 0x" + hr.ToString("X8"));

            hr = _reader.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, false);
            if (hr < 0) throw new IOException("禁用无关流失败: 0x" + hr.ToString("X8"));

            hr = _reader.SetStreamSelection(MF_SOURCE_READER_FIRST_AUDIO_STREAM, true);
            if (hr < 0) throw new IOException("未找到音频流: 0x" + hr.ToString("X8"));

            int nativeRate = 44100, nativeCh = 2, nativeBits = 16, nativeBr = 0;
            hr = _reader.GetNativeMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, out var native);
            if (hr >= 0 && native != null)
            {
                try
                {
                    native.GetUINT32(ref MF_MT_AUDIO_NUM_CHANNELS, out int c);
                    native.GetUINT32(ref MF_MT_AUDIO_SAMPLES_PER_SECOND, out int r);
                    native.GetUINT32(ref MF_MT_AUDIO_BITS_PER_SAMPLE, out int b);
                    native.GetUINT32(ref MF_MT_AUDIO_AVG_BYTES_PER_SEC, out int bytesPerSec);
                    if (c > 0) nativeCh = c;
                    if (r > 0) nativeRate = r;
                    if (b > 0) nativeBits = b;
                    if (bytesPerSec > 0) nativeBr = (bytesPerSec * 8) / 1000;
                }
                finally { SafeRelease(native); }
            }

            SourceSampleRate = nativeRate;
            SourceChannels = nativeCh;
            SourceBitsPerSample = nativeBits;
            SourceBitrateKbps = nativeBr;

            int negotiated = -1;
            if (forcedFormat != null && forcedFormat.SampleRate > 0 && forcedFormat.Channels > 0)
            {
                negotiated = TrySetMediaType(forcedFormat.Subtype, forcedFormat.BitsPerSample, forcedFormat.Channels, forcedFormat.SampleRate);
                if (negotiated < 0)
                    negotiated = TrySetMediaType(MFAudioFormat_PCM, 16, forcedFormat.Channels, forcedFormat.SampleRate);
                if (negotiated < 0)
                    negotiated = TrySetMediaType(MFAudioFormat_Float, 32, forcedFormat.Channels, forcedFormat.SampleRate);
                if (negotiated < 0)
                    negotiated = TrySetMediaType(MFAudioFormat_PCM, 16, 0, forcedFormat.SampleRate);
            }
            else
            {
                negotiated = TrySetMediaType(MFAudioFormat_PCM, 16, nativeCh, nativeRate);
                if (negotiated < 0)
                    negotiated = TrySetMediaType(MFAudioFormat_Float, 32, nativeCh, nativeRate);
                if (negotiated < 0)
                    negotiated = TrySetMediaType(MFAudioFormat_PCM, 24, nativeCh, nativeRate);
                if (negotiated < 0)
                    negotiated = TrySetMediaType(MFAudioFormat_PCM, 16, 0, nativeRate);
                if (negotiated < 0)
                    negotiated = TrySetMediaType(MFAudioFormat_PCM, 16, 0, 0);
            }

            if (negotiated < 0)
                throw new IOException("无法协商 PCM/Float 输出: 0x" + negotiated.ToString("X8"));

            RefreshActualFormat(nativeCh, nativeRate, nativeBits);
            SetOutputChannelMapping(forcedOutputChannels);
            QueryDurationMs();
        }

        public void SetOutputChannelMapping(int? forcedOutputChannels)
        {
            int outCh = forcedOutputChannels.HasValue && forcedOutputChannels.Value > 0
                ? forcedOutputChannels.Value
                : (_rawStreamChannels > 2 ? 2 : Math.Max(1, _rawStreamChannels));
            _targetOutputChannels = Math.Max(1, outCh);
            EnsureFrameCarryCapacity();

            _cachedNegotiatedFormat = new NegotiatedAudioFormat
            {
                Subtype = _actualSubtype,
                BitsPerSample = _actualBits,
                SampleRate = SampleRate,
                Channels = _rawStreamChannels
            };
        }

        private void EnsureFrameCarryCapacity()
        {
            int rawCh = Math.Max(1, _rawStreamChannels);
            if (_rawFrameCarry.Length < rawCh * 2)
                _rawFrameCarry = new short[rawCh * 2];
            int bytesPerSample = GetBytesPerSample();
            int neededBytes = Math.Max(64, bytesPerSample * rawCh * 2);
            if (_rawSampleCarry.Length < neededBytes)
                _rawSampleCarry = new byte[neededBytes];
        }

        private int GetBytesPerSample()
        {
            return (_actualSubtype == MFAudioFormat_Float && _actualBits == 32) ? 4
                 : _actualBits == 24 ? 3
                 : _actualBits == 32 ? 4
                 : _actualBits == 8  ? 1
                 : 2;
        }

        private void QueryDurationMs()
        {
            DurationMs = 0;
            if (_reader == null) return;
            IntPtr pVar = Marshal.AllocHGlobal(24);
            try
            {
                ZeroMemory(pVar, 24);
                int hr = _reader.GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE, ref MF_PD_DURATION, pVar);
                if (hr >= 0)
                {
                    ushort vt = (ushort)Marshal.ReadInt16(pVar, 0);
                    if (vt == VT_UI8 || vt == VT_I8)
                    {
                        long hns = Marshal.ReadInt64(pVar, 8);
                        if (hns > 0) DurationMs = hns / 10000L;
                    }
                }
            }
            catch { }
            finally
            {
                try { PropVariantClear(pVar); } catch { }
                Marshal.FreeHGlobal(pVar);
            }
        }

        public void SeekToMs(long targetMs)
        {
            if (_reader == null || SampleRate <= 0) return;
            targetMs = Math.Max(0, targetMs);
            long hns = targetMs * 10000L;
            IntPtr pVar = Marshal.AllocHGlobal(24);
            try
            {
                ZeroMemory(pVar, 24);
                Marshal.WriteInt16(pVar, 0, unchecked((short)VT_I8));
                Marshal.WriteInt64(pVar, 8, hns);
                Guid guidNull = Guid.Empty;
                int hr = _reader.SetCurrentPosition(ref guidNull, pVar);
                if (hr >= 0)
                {
                    _rawSampleCarryLen = 0;
                    _rawFrameCarrySamples = 0;
                    _pendingOutOffset = 0;
                    _pendingOutCount = 0;
                }
            }
            finally
            {
                try { PropVariantClear(pVar); } catch { }
                Marshal.FreeHGlobal(pVar);
            }
        }

        private static void ZeroMemory(IntPtr ptr, int size)
        {
            for (int i = 0; i < size; i++)
                Marshal.WriteByte(ptr, i, 0);
        }

        private void RefreshActualFormat(int fallbackCh, int fallbackRate, int fallbackBits)
        {
            _rawStreamChannels = Math.Max(1, fallbackCh);
            SampleRate = Math.Max(8000, fallbackRate);
            _actualSubtype = MFAudioFormat_PCM;
            _actualBits = fallbackBits > 0 ? fallbackBits : 16;

            int hr = _reader.GetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, out var actual);
            if (hr >= 0 && actual != null)
            {
                try
                {
                    if (actual.GetGUID(ref MF_MT_SUBTYPE, out Guid sub) >= 0)
                        _actualSubtype = sub;
                    if (actual.GetUINT32(ref MF_MT_AUDIO_BITS_PER_SAMPLE, out int bits) >= 0 && bits > 0)
                        _actualBits = bits;
                    if (actual.GetUINT32(ref MF_MT_AUDIO_NUM_CHANNELS, out int ach) >= 0 && ach > 0)
                        _rawStreamChannels = ach;
                    if (actual.GetUINT32(ref MF_MT_AUDIO_SAMPLES_PER_SECOND, out int arate) >= 0 && arate > 0)
                        SampleRate = arate;
                }
                finally { SafeRelease(actual); }
            }

            EnsureFrameCarryCapacity();
        }

        private int TrySetMediaType(Guid subtype, int bitsPerSample, int channels, int sampleRate)
        {
            int hr = MFCreateMediaType(out var target);
            if (hr < 0 || target == null) return hr;

            try
            {
                var major = MFMediaType_Audio;
                var sub = subtype;
                hr = target.SetGUID(ref MF_MT_MAJOR_TYPE, ref major);
                if (hr < 0) return hr;

                hr = target.SetGUID(ref MF_MT_SUBTYPE, ref sub);
                if (hr < 0) return hr;

                if (bitsPerSample > 0)
                {
                    hr = target.SetUINT32(ref MF_MT_AUDIO_BITS_PER_SAMPLE, bitsPerSample);
                    if (hr < 0) return hr;
                }

                if (channels > 0)
                    target.SetUINT32(ref MF_MT_AUDIO_NUM_CHANNELS, channels);

                if (sampleRate > 0)
                    target.SetUINT32(ref MF_MT_AUDIO_SAMPLES_PER_SECOND, sampleRate);

                if (bitsPerSample > 0 && channels > 0 && sampleRate > 0)
                    target.SetUINT32(ref MF_MT_AUDIO_AVG_BYTES_PER_SEC, sampleRate * channels * (bitsPerSample / 8));

                return _reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, IntPtr.Zero, target);
            }
            finally { SafeRelease(target); }
        }

        private void AppendPendingOutput(short[] src, int offset, int count)
        {
            if (count <= 0) return;
            if (_pendingOutCount == 0)
                _pendingOutOffset = 0;

            if (_pendingOutOffset + _pendingOutCount + count > _pendingOutSamples.Length)
            {
                if (_pendingOutOffset > 0)
                {
                    Array.Copy(_pendingOutSamples, _pendingOutOffset, _pendingOutSamples, 0, _pendingOutCount);
                    _pendingOutOffset = 0;
                }
                if (_pendingOutCount + count > _pendingOutSamples.Length)
                {
                    int newCap = Math.Max(_pendingOutSamples.Length * 2, _pendingOutCount + count + 4096);
                    var grown = new short[newCap];
                    if (_pendingOutCount > 0)
                        Array.Copy(_pendingOutSamples, 0, grown, 0, _pendingOutCount);
                    _pendingOutSamples = grown;
                    _pendingOutOffset = 0;
                }
            }

            Array.Copy(src, offset, _pendingOutSamples, _pendingOutOffset + _pendingOutCount, count);
            _pendingOutCount += count;
        }

        private int DrainPendingOutput(short[] destPcm, int destOffset, int maxSamples)
        {
            if (_pendingOutCount <= 0 || maxSamples <= 0) return 0;
            int n = Math.Min(_pendingOutCount, maxSamples);
            Array.Copy(_pendingOutSamples, _pendingOutOffset, destPcm, destOffset, n);
            _pendingOutOffset += n;
            _pendingOutCount -= n;
            if (_pendingOutCount == 0)
                _pendingOutOffset = 0;
            return n;
        }

        private void ConvertRawSamplesToOutput(short[] rawSamples, int rawSampleCount)
        {
            if (rawSampleCount <= 0) return;
            int rawCh = Math.Max(1, _rawStreamChannels);
            int outCh = Math.Max(1, _targetOutputChannels);

            int carryCap = rawCh * 2;
            if (_rawFrameCarry.Length < carryCap)
                _rawFrameCarry = new short[carryCap];

            int totalAvailable = _rawFrameCarrySamples + rawSampleCount;
            if (totalAvailable < rawCh)
            {
                Array.Copy(rawSamples, 0, _rawFrameCarry, _rawFrameCarrySamples, rawSampleCount);
                _rawFrameCarrySamples += rawSampleCount;
                return;
            }

            int completeFrames = totalAvailable / rawCh;
            int remSamples = totalAvailable - completeFrames * rawCh;

            int scratchNeeded = completeFrames * rawCh;
            if (_rawSampleScratch.Length < scratchNeeded)
                _rawSampleScratch = new short[scratchNeeded];

            int copiedFromCarry = Math.Min(_rawFrameCarrySamples, scratchNeeded);
            if (copiedFromCarry > 0)
                Array.Copy(_rawFrameCarry, 0, _rawSampleScratch, 0, copiedFromCarry);

            int fromInputCount = scratchNeeded - copiedFromCarry;
            if (fromInputCount > 0)
                Array.Copy(rawSamples, 0, _rawSampleScratch, copiedFromCarry, fromInputCount);

            if (remSamples > 0)
            {
                int tailStart = fromInputCount;
                int tailLen = rawSampleCount - tailStart;
                if (tailLen > 0)
                    Array.Copy(rawSamples, tailStart, _rawFrameCarry, 0, tailLen);
                _rawFrameCarrySamples = tailLen;
            }
            else
            {
                _rawFrameCarrySamples = 0;
            }

            if (rawCh == outCh)
            {
                AppendPendingOutput(_rawSampleScratch, 0, completeFrames * outCh);
                return;
            }

            var converted = new short[completeFrames * outCh];

            if (rawCh == 1 && outCh == 2)
            {
                for (int f = 0; f < completeFrames; f++)
                {
                    short s = _rawSampleScratch[f];
                    converted[f * 2] = s;
                    converted[f * 2 + 1] = s;
                }
            }
            else if (rawCh > 2 && outCh == 2)
            {
                for (int f = 0; f < completeFrames; f++)
                {
                    int i = f * rawCh;
                    float l = _rawSampleScratch[i];
                    float r = _rawSampleScratch[i + 1];
                    float norm = 1f;

                    if (rawCh == 4)
                    {
                        l += 0.707f * _rawSampleScratch[i + 2];
                        r += 0.707f * _rawSampleScratch[i + 3];
                        norm += 0.707f;
                    }
                    else
                    {
                        float c = 0.707f * _rawSampleScratch[i + 2];
                        l += c;
                        r += c;
                        norm += 0.707f;
                        int first = rawCh >= 6 ? 4 : 3;
                        if (rawCh - first >= 2)
                        {
                            for (int k = first; k + 1 < rawCh; k += 2)
                            {
                                l += 0.707f * _rawSampleScratch[i + k];
                                r += 0.707f * _rawSampleScratch[i + k + 1];
                                norm += 0.707f;
                            }
                        }
                    }

                    converted[f * 2] = (short)Math.Max(-32768f, Math.Min(32767f, l / norm));
                    converted[f * 2 + 1] = (short)Math.Max(-32768f, Math.Min(32767f, r / norm));
                }
            }
            else if (rawCh > 1 && outCh == 1)
            {
                for (int f = 0; f < completeFrames; f++)
                {
                    int i = f * rawCh;
                    float sum = 0f;
                    for (int c = 0; c < rawCh; c++)
                        sum += _rawSampleScratch[i + c];
                    converted[f] = (short)Math.Max(-32768f, Math.Min(32767f, sum / rawCh));
                }
            }
            else
            {
                for (int f = 0; f < completeFrames; f++)
                {
                    int i = f * rawCh;
                    int o = f * outCh;
                    for (int c = 0; c < outCh; c++)
                        converted[o + c] = _rawSampleScratch[i + (c % rawCh)];
                }
            }

            AppendPendingOutput(converted, 0, converted.Length);
        }

        public int ReadNextPcmChunk(short[] destPcm, float gain, CancellationToken ct)
        {
            if (_reader == null) throw new InvalidOperationException("SourceReader 尚未打开");
            if (destPcm == null || destPcm.Length == 0) return 0;

            int outCh = Math.Max(1, _targetOutputChannels);
            int maxOutSamples = destPcm.Length - (destPcm.Length % outCh);
            if (maxOutSamples <= 0) return 0;

            int outIdx = DrainPendingOutput(destPcm, 0, maxOutSamples);
            int emptySampleRetries = 0;

            while (outIdx < maxOutSamples)
            {
                ct.ThrowIfCancellationRequested();

                IntPtr pSample = IntPtr.Zero;
                int hr = _reader.ReadSample(
                    MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0,
                    out _, out int flags, out _, out pSample);

                if (hr < 0)
                {
                    SafeReleasePtr(pSample);
                    throw new IOException("读取音频样本失败: 0x" + hr.ToString("X8"));
                }
                if ((flags & MF_SOURCE_READERF_ERROR) != 0)
                {
                    SafeReleasePtr(pSample);
                    throw new IOException("音频流解码过程中发生错误");
                }
                if ((flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) != 0)
                {
                    RefreshActualFormat(_rawStreamChannels, SampleRate, _actualBits);
                    SetOutputChannelMapping(_targetOutputChannels);
                    outCh = Math.Max(1, _targetOutputChannels);
                    maxOutSamples = destPcm.Length - (destPcm.Length % outCh);
                }
                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    SafeReleasePtr(pSample);
                    break;
                }
                if (pSample == IntPtr.Zero)
                {
                    emptySampleRetries++;
                    if (emptySampleRetries > 256) break;
                    continue;
                }
                emptySampleRetries = 0;

                IMFSample sample = null;
                try
                {
                    sample = (IMFSample)Marshal.GetObjectForIUnknown(pSample);
                    SafeReleasePtr(pSample);
                    pSample = IntPtr.Zero;

                    IntPtr pBuffer = IntPtr.Zero;
                    hr = sample.ConvertToContiguousBuffer(out pBuffer);
                    if (hr < 0 || pBuffer == IntPtr.Zero)
                        throw new IOException("合并音频缓冲区失败: 0x" + hr.ToString("X8"));

                    IMFMediaBuffer buffer = null;
                    try
                    {
                        buffer = (IMFMediaBuffer)Marshal.GetObjectForIUnknown(pBuffer);
                        SafeReleasePtr(pBuffer);
                        pBuffer = IntPtr.Zero;

                        hr = buffer.Lock(out IntPtr ptr, out _, out int len);
                        if (hr < 0)
                            throw new IOException("锁定音频缓冲区失败: 0x" + hr.ToString("X8"));

                        try
                        {
                            if (ptr != IntPtr.Zero && len > 0)
                            {
                                if (_streamByteScratch.Length < len)
                                    _streamByteScratch = new byte[len];
                                Marshal.Copy(ptr, _streamByteScratch, 0, len);
                                ProcessRawBytes(_streamByteScratch, len);
                                outIdx += DrainPendingOutput(destPcm, outIdx, maxOutSamples - outIdx);
                            }
                        }
                        finally { buffer.Unlock(); }
                    }
                    finally
                    {
                        SafeRelease(buffer);
                        SafeReleasePtr(pBuffer);
                    }
                }
                finally
                {
                    SafeRelease(sample);
                    SafeReleasePtr(pSample);
                }
            }

            int exactOutSamples = outIdx - (outIdx % outCh);
            if (exactOutSamples > 0 && Math.Abs(gain - 1f) >= 0.005f)
                ApplyGainInPlace(destPcm, exactOutSamples, gain);

            return exactOutSamples;
        }

        private void ProcessRawBytes(byte[] raw, int len)
        {
            if (raw == null || len <= 0) return;
            int bytesPerSample = GetBytesPerSample();
            if (_rawSampleCarry.Length < bytesPerSample * 2)
                _rawSampleCarry = new byte[bytesPerSample * 2];

            int p = 0;
            int decodedCount = 0;
            var tempDecoded = new short[(len + _rawSampleCarryLen) / Math.Max(1, bytesPerSample) + 2];

            if (_rawSampleCarryLen > 0)
            {
                int need = bytesPerSample - _rawSampleCarryLen;
                int take = Math.Min(need, len);
                Buffer.BlockCopy(raw, 0, _rawSampleCarry, _rawSampleCarryLen, take);
                _rawSampleCarryLen += take;
                p += take;
                if (_rawSampleCarryLen == bytesPerSample)
                {
                    tempDecoded[decodedCount++] = DecodeSingleSample(_rawSampleCarry, 0, _actualSubtype, _actualBits);
                    _rawSampleCarryLen = 0;
                }
            }

            int remain = len - p;
            int fullSamples = remain / bytesPerSample;
            for (int s = 0; s < fullSamples; s++)
            {
                tempDecoded[decodedCount++] = DecodeSingleSample(raw, p + s * bytesPerSample, _actualSubtype, _actualBits);
            }

            int consumed = fullSamples * bytesPerSample;
            int left = remain - consumed;
            if (left > 0)
            {
                Buffer.BlockCopy(raw, p + consumed, _rawSampleCarry, 0, left);
                _rawSampleCarryLen = left;
            }

            if (decodedCount > 0)
                ConvertRawSamplesToOutput(tempDecoded, decodedCount);
        }

        private static short DecodeSingleSample(byte[] buf, int off, Guid subtype, int bits)
        {
            if (subtype == MFAudioFormat_Float && bits == 32)
            {
                float f = BitConverter.ToSingle(buf, off);
                if (float.IsNaN(f)) f = 0f;
                f = Math.Max(-1f, Math.Min(1f, f));
                return (short)Math.Round(f * 32767f);
            }
            if (bits == 24)
            {
                int b0 = buf[off];
                int b1 = buf[off + 1];
                int b2 = (sbyte)buf[off + 2];
                int val24 = (b2 << 16) | (b1 << 8) | b0;
                return (short)(val24 >> 8);
            }
            if (bits == 32)
            {
                int val32 = BitConverter.ToInt32(buf, off);
                return (short)(val32 >> 16);
            }
            if (bits == 8)
            {
                return (short)((buf[off] - 128) << 8);
            }
            return BitConverter.ToInt16(buf, off);
        }

        private static void ApplyGainInPlace(short[] pcm, int length, float gain)
        {
            const double kneeStart = 28000.0;
            const double maxVal = 32767.0;
            const double headroom = maxVal - kneeStart;

            for (int i = 0; i < length; i++)
            {
                double v = pcm[i] * (double)gain;
                double abs = Math.Abs(v);
                if (abs > kneeStart)
                {
                    double over = abs - kneeStart;
                    double compressed = kneeStart + headroom * (over / (over + headroom));
                    v = v >= 0 ? compressed : -compressed;
                }
                if (v > 32767.0) v = 32767.0;
                else if (v < -32768.0) v = -32768.0;
                pcm[i] = (short)v;
            }
        }

        private static void SafeRelease(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
            }
        }

        private static void SafeReleasePtr(IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                try { Marshal.Release(ptr); } catch { }
            }
        }

        public void Close()
        {
            SafeRelease(_reader);
            _reader = null;
            _rawSampleCarryLen = 0;
            _rawFrameCarrySamples = 0;
            _pendingOutOffset = 0;
            _pendingOutCount = 0;
            DurationMs = 0;
        }

        public void Dispose() => Close();
    }

    public sealed class WasapiPlayer : IDisposable
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject
        {
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            [PreserveSig] int GetBufferSize(out uint bufferFrames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint paddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioRenderClient
        {
            [PreserveSig] int GetBuffer(uint framesRequested, out IntPtr data);
            [PreserveSig] int ReleaseBuffer(uint framesWritten, uint flags);
        }

        [ComImport, Guid("93014887-242D-4068-8A15-CF5E93B90FE3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioStreamVolume
        {
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetChannelVolume(uint index, float level);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WAVEFORMATEX
        {
            public short wFormatTag;
            public short nChannels;
            public int nSamplesPerSec;
            public int nAvgBytesPerSec;
            public short nBlockAlign;
            public short wBitsPerSample;
            public short cbSize;
        }

        private sealed class WasapiDevice : IDisposable
        {
            private const int DataFlowRender = 0;
            private const int RoleMultimedia = 1;
            private const int ClsCtxAll = 0x17;
            private const int ShareModeShared = 0;
            private const uint StreamFlagsAutoConvertPcm = 0x80000000;
            private const uint StreamFlagsSrcDefaultQuality = 0x08000000;
            private const long BufferDuration = 3000000;

            private IMMDeviceEnumerator _enumerator;
            private IMMDevice _device;
            private IAudioClient _client;
            private IAudioRenderClient _render;
            private IAudioStreamVolume _streamVolume;
            private string _deviceId;
            private short[] _transfer = new short[0];
            private float _appliedVolume = -1f;
            private uint _bufferFrames;

            public int Channels { get; private set; }
            public bool Started { get; private set; }

            public WasapiDevice(int sampleRate, int channels)
            {
                Channels = Math.Max(1, channels);
                int safeRate = Math.Max(8000, sampleRate);
                IntPtr formatPtr = IntPtr.Zero;
                try
                {
                    _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    Check(_enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out _device), "GetDefaultAudioEndpoint");
                    Check(_device.GetId(out _deviceId), "GetId");

                    Guid iid = typeof(IAudioClient).GUID;
                    Check(_device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object client), "Activate");
                    _client = (IAudioClient)client;

                    var format = new WAVEFORMATEX
                    {
                        wFormatTag = 1,
                        nChannels = (short)Channels,
                        nSamplesPerSec = safeRate,
                        wBitsPerSample = 16,
                        nBlockAlign = (short)(Channels * sizeof(short)),
                        nAvgBytesPerSec = safeRate * Channels * sizeof(short),
                        cbSize = 0
                    };
                    formatPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEX>());
                    Marshal.StructureToPtr(format, formatPtr, false);

                    Check(_client.Initialize(ShareModeShared, StreamFlagsAutoConvertPcm | StreamFlagsSrcDefaultQuality,
                                             BufferDuration, 0, formatPtr, IntPtr.Zero), "Initialize");
                    Check(_client.GetBufferSize(out _bufferFrames), "GetBufferSize");

                    Guid renderIid = typeof(IAudioRenderClient).GUID;
                    Check(_client.GetService(ref renderIid, out object render), "GetService");
                    _render = (IAudioRenderClient)render;

                    Guid volumeIid = typeof(IAudioStreamVolume).GUID;
                    Check(_client.GetService(ref volumeIid, out object volume), "GetService");
                    _streamVolume = (IAudioStreamVolume)volume;
                }
                catch
                {
                    Dispose();
                    throw;
                }
                finally
                {
                    if (formatPtr != IntPtr.Zero) Marshal.FreeHGlobal(formatPtr);
                }
            }

            private static void Check(int hr, string operation)
            {
                if (hr < 0)
                    throw new COMException("WASAPI " + operation + " 失败，错误码: 0x" + hr.ToString("X8"), hr);
            }

            public bool IsDefaultDeviceChanged()
            {
                if (_enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out IMMDevice current) < 0)
                    return false;
                try
                {
                    return current.GetId(out string id) >= 0 && id != _deviceId;
                }
                finally
                {
                    Marshal.ReleaseComObject(current);
                }
            }

            public void SetVolume(float volume)
            {
                if (volume == _appliedVolume) return;
                Check(_streamVolume.GetChannelCount(out uint count), "GetChannelCount");
                for (uint i = 0; i < count; i++)
                    Check(_streamVolume.SetChannelVolume(i, volume), "SetChannelVolume");
                _appliedVolume = volume;
            }

            public int GetPaddingFrames()
            {
                Check(_client.GetCurrentPadding(out uint padding), "GetCurrentPadding");
                return (int)padding;
            }

            public int Write(short[] pcm, int sampleOffset, int sampleCount)
            {
                int frames = Math.Min((int)_bufferFrames - GetPaddingFrames(), sampleCount / Channels);
                if (frames <= 0) return 0;

                int samples = frames * Channels;
                if (_transfer.Length < samples) _transfer = new short[samples];
                Array.Copy(pcm, sampleOffset, _transfer, 0, samples);

                Check(_render.GetBuffer((uint)frames, out IntPtr data), "GetBuffer");
                Marshal.Copy(_transfer, 0, data, samples);
                Check(_render.ReleaseBuffer((uint)frames, 0), "ReleaseBuffer");
                return samples;
            }

            public void Start()
            {
                if (Started) return;
                Check(_client.Start(), "Start");
                Started = true;
            }

            public void Stop()
            {
                if (!Started) return;
                Check(_client.Stop(), "Stop");
                Started = false;
            }

            public void Dispose()
            {
                if (_client != null)
                {
                    try { _client.Stop(); } catch { }
                }
                Release(ref _streamVolume);
                Release(ref _render);
                Release(ref _client);
                Release(ref _device);
                Release(ref _enumerator);
                Started = false;
            }

            private static void Release<T>(ref T instance) where T : class
            {
                if (instance == null) return;
                try { Marshal.ReleaseComObject(instance); } catch { }
                instance = null;
            }
        }

        private const uint COINIT_MULTITHREADED = 0x0;
        private const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
        private const int AUDCLNT_E_RESOURCES_INVALIDATED = unchecked((int)0x88890026);

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        private readonly object _sync = new object();
        private CancellationTokenSource _feedCts;
        private Thread _feedThread;
        private long _generation;

        private string _filePath;
        private NegotiatedAudioFormat _negotiatedFormat;
        private float _gain = 1f;
        private bool _normalizeEnabled = true;
        private AudioNormalizer _normalizer;
        private AudioEffectPipeline _effectPipeline;
        private int _sampleRate;
        private int _channels;
        private long _startPositionMs;
        private long _playedFrames;
        private long _totalDurationMs;
        private volatile float _volume = 0.85f;

        public bool IsLoaded { get; private set; }
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }

        public long TotalDurationMs
        {
            get { lock (_sync) return _totalDurationMs; }
            private set { lock (_sync) _totalDurationMs = value; }
        }

        public int ActiveSampleRate
        {
            get { lock (_sync) return _sampleRate; }
        }

        public int ActiveChannels
        {
            get { lock (_sync) return _channels; }
        }

        public float ActiveGain
        {
            get { lock (_sync) return _gain; }
        }

        public event Action PlaybackCompleted;
        public event Action<string> PlaybackFailed;

        public float Volume
        {
            get => _volume;
            set => _volume = Math.Max(0f, Math.Min(1f, value));
        }

        public void StartStream(string filePath, AudioNormalizer normalizer,
                                Action<int, int, int, int, int, float> onFormatReady = null,
                                AudioEffectPipeline effectPipeline = null)
        {
            Close();
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("找不到音频文件", filePath);

            int srcRate = 0, srcBits = 0, srcBr = 0, devRate = 0, devCh = 0;
            long durMs = 0;
            NegotiatedAudioFormat fmtSnap;

            int comHr = CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED);
            bool needUninit = comHr >= 0;
            try
            {
                using var probe = new MfPcmDecoder();
                probe.Open(filePath);
                if (probe.SampleRate <= 0)
                    throw new InvalidOperationException("无效的采样率: " + probe.SampleRate);

                int outCh = probe.Channels > 2 ? 2 : Math.Max(1, probe.Channels);
                devRate = probe.SampleRate;
                devCh = outCh;
                durMs = probe.DurationMs;
                fmtSnap = probe.NegotiatedFormat.Clone();

                srcRate = probe.SourceSampleRate > 0 ? probe.SourceSampleRate : probe.SampleRate;
                srcBits = probe.SourceBitsPerSample > 0 ? probe.SourceBitsPerSample : probe.BitsPerSample;
                srcBr = probe.SourceBitrateKbps;
            }
            finally
            {
                if (needUninit)
                {
                    try { CoUninitialize(); } catch { }
                }
            }

            lock (_sync)
            {
                _filePath = filePath;
                _normalizer = normalizer;
                _effectPipeline = effectPipeline;
                _normalizeEnabled = normalizer != null && normalizer.Enabled;
                _gain = 1f;
                _negotiatedFormat = fmtSnap;
                _sampleRate = devRate;
                _channels = devCh;
                _totalDurationMs = durMs;
                _startPositionMs = 0;
                _playedFrames = 0;
                IsLoaded = true;
            }

            onFormatReady?.Invoke(srcRate, srcBits, srcBr, devRate, devCh, 1f);
            StartFromMs(0, startPaused: false);
        }

        public void PlayOrResume()
        {
            long resumeMs;
            lock (_sync)
            {
                if (!IsLoaded) return;
                if (IsPaused && _feedThread != null && _feedThread.IsAlive)
                {
                    IsPaused = false;
                    IsPlaying = true;
                    return;
                }
                if (IsPlaying) return;
                resumeMs = GetPositionMsLocked();
            }
            StartFromMs(resumeMs, startPaused: false);
        }

        public void Pause()
        {
            lock (_sync)
            {
                if (!IsPlaying) return;
                IsPlaying = false;
                IsPaused = true;
            }
        }

        public void Stop()
        {
            StopFeedWorker();
            lock (_sync)
            {
                _startPositionMs = 0;
                _playedFrames = 0;
                IsPlaying = false;
                IsPaused = false;
            }
        }

        public void SeekMs(long targetMs)
        {
            long clamped;
            bool keepPaused;
            lock (_sync)
            {
                if (!IsLoaded) return;
                clamped = _totalDurationMs > 0
                    ? Math.Max(0, Math.Min(_totalDurationMs, targetMs))
                    : Math.Max(0, targetMs);
                keepPaused = IsPaused;
            }
            StartFromMs(clamped, startPaused: keepPaused);
        }

        public long GetPositionMs()
        {
            lock (_sync)
            {
                return GetPositionMsLocked();
            }
        }

        private long GetPositionMsLocked()
        {
            if (!IsLoaded) return 0;
            long playedMs = _sampleRate > 0 ? (_playedFrames * 1000L) / _sampleRate : 0;
            long curMs = _startPositionMs + playedMs;
            return _totalDurationMs > 0 ? Math.Max(0, Math.Min(_totalDurationMs, curMs)) : Math.Max(0, curMs);
        }

        private void StartFromMs(long startMs, bool startPaused)
        {
            StopFeedWorker();

            var newCts = new CancellationTokenSource();
            var token = newCts.Token;
            Exception openError = null;

            using var ready = new ManualResetEventSlim(false);
            Thread thread;

            lock (_sync)
            {
                if (!IsLoaded || string.IsNullOrEmpty(_filePath))
                {
                    newCts.Dispose();
                    return;
                }

                long gen = ++_generation;
                _startPositionMs = startMs;
                _playedFrames = 0;
                IsPlaying = !startPaused;
                IsPaused = startPaused;

                string pathSnap = _filePath;
                NegotiatedAudioFormat fmtSnap = _negotiatedFormat?.Clone();
                int rateSnap = _sampleRate;
                int chSnap = _channels;
                float gainSnap = _gain;
                bool normSnap = _normalizeEnabled;
                AudioNormalizer normRef = _normalizer;
                AudioEffectPipeline pipelineRef = _effectPipeline;

                thread = new Thread(() => FeedLoop(gen, pathSnap, fmtSnap, rateSnap, chSnap, startMs, gainSnap, normSnap, normRef, pipelineRef,
                                                   ready, ex => openError = ex, token))
                {
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal
                };
                thread.SetApartmentState(ApartmentState.MTA);

                _feedCts = newCts;
                _feedThread = thread;
                thread.Start();
            }

            ready.Wait();

            if (openError != null)
            {
                lock (_sync)
                {
                    IsPlaying = false;
                    IsPaused = false;
                }
                throw new InvalidOperationException("打开音频输出设备失败: " + openError.Message, openError);
            }
        }

        private bool IsGenerationCurrent(long gen, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return false;
            lock (_sync)
            {
                return _generation == gen;
            }
        }

        private void FeedLoop(long generation, string filePath, NegotiatedAudioFormat forcedFormat,
                              int sampleRate, int channels, long startMs, float initialGain,
                              bool normalizeEnabled, AudioNormalizer normalizer, AudioEffectPipeline effectPipeline,
                              ManualResetEventSlim ready, Action<Exception> openFailed, CancellationToken ct)
        {
            int outChannels = Math.Max(1, channels);
            int safeSampleRate = Math.Max(8000, sampleRate);

            int comHr = CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED);
            bool needUninit = comHr >= 0;
            MfPcmDecoder decoder = null;
            WasapiDevice device = null;

            try
            {
                try
                {
                    device = new WasapiDevice(safeSampleRate, outChannels);
                    device.SetVolume(_volume);
                }
                catch (Exception ex)
                {
                    openFailed(ex);
                    return;
                }
                finally
                {
                    ready.Set();
                }

                effectPipeline?.Reset();
                decoder = new MfPcmDecoder();
                decoder.Open(filePath, forcedFormat, outChannels);

                if (decoder.SampleRate != safeSampleRate || decoder.Channels != outChannels)
                {
                    int actualRate = decoder.SampleRate > 0 ? decoder.SampleRate : safeSampleRate;
                    int actualCh = decoder.Channels > 0 ? decoder.Channels : outChannels;

                    lock (_sync)
                    {
                        if (_generation != generation || ct.IsCancellationRequested)
                            return;

                        _sampleRate = actualRate;
                        _channels = actualCh;
                        _negotiatedFormat = decoder.NegotiatedFormat.Clone();
                    }

                    safeSampleRate = actualRate;
                    outChannels = actualCh;
                    device.Dispose();
                    device = new WasapiDevice(safeSampleRate, outChannels);
                }

                int chunkSamples = Math.Max(16384, (safeSampleRate * outChannels) / 4);
                chunkSamples -= chunkSamples % outChannels;
                if (chunkSamples < outChannels) chunkSamples = outChannels;
                var pcmChunk = new short[chunkSamples];

                if (startMs > 0)
                    decoder.SeekToMs(startMs);

                lock (_sync)
                {
                    if (_generation == generation)
                        _totalDurationMs = decoder.DurationMs > 0 ? decoder.DurationMs : 0;
                }

                float effectiveGain = initialGain;
                bool gainComputed = false;
                bool reachedEnd = false;
                int pendingOffset = 0;
                int pendingCount = 0;
                long writtenFrames = 0;
                long playedFrames = 0;
                var deviceCheck = Stopwatch.StartNew();

                while (IsGenerationCurrent(generation, ct))
                {
                    try
                    {
                        if (device == null)
                        {
                            device = new WasapiDevice(safeSampleRate, outChannels);
                            long resumeMs = startMs + (playedFrames * 1000L) / safeSampleRate;
                            decoder.SeekToMs(resumeMs);
                            writtenFrames = playedFrames;
                            pendingOffset = 0;
                            pendingCount = 0;
                            reachedEnd = false;
                        }

                        if (deviceCheck.ElapsedMilliseconds >= 500)
                        {
                            deviceCheck.Restart();
                            if (device.IsDefaultDeviceChanged())
                            {
                                device.Dispose();
                                device = null;
                                continue;
                            }
                        }

                        device.SetVolume(_volume);

                        while (IsGenerationCurrent(generation, ct))
                        {
                            if (pendingCount == 0)
                            {
                                if (reachedEnd) break;

                                int readSamples = decoder.ReadNextPcmChunk(pcmChunk, 1f, ct);
                                if (readSamples <= 0)
                                {
                                    reachedEnd = true;
                                    break;
                                }

                                if (normalizeEnabled && normalizer != null && !gainComputed)
                                {
                                    var sampleSlice = new short[readSamples];
                                    Array.Copy(pcmChunk, 0, sampleSlice, 0, readSamples);
                                    effectiveGain = normalizer.ComputeGain(sampleSlice);
                                    lock (_sync)
                                    {
                                        if (_generation == generation)
                                            _gain = effectiveGain;
                                    }
                                    gainComputed = true;
                                }
                                if (normalizeEnabled && Math.Abs(effectiveGain - 1f) >= 0.005f)
                                    ApplyGainInPlace(pcmChunk, readSamples, effectiveGain);

                                effectPipeline?.ProcessPcmChunk(pcmChunk, readSamples, safeSampleRate, outChannels);

                                pendingOffset = 0;
                                pendingCount = readSamples - (readSamples % outChannels);
                                if (pendingCount == 0) continue;
                            }

                            int written = device.Write(pcmChunk, pendingOffset, pendingCount);
                            if (written == 0) break;
                            pendingOffset += written;
                            pendingCount -= written;
                            writtenFrames += written / outChannels;
                        }

                        bool paused;
                        lock (_sync) { paused = IsPaused; }
                        if (paused) device.Stop();
                        else device.Start();

                        int padding = device.GetPaddingFrames();
                        playedFrames = Math.Max(playedFrames, writtenFrames - padding);
                        lock (_sync)
                        {
                            if (_generation == generation)
                                _playedFrames = playedFrames;
                        }

                        if (!paused && reachedEnd && pendingCount == 0 && padding == 0)
                        {
                            if (IsGenerationCurrent(generation, ct))
                            {
                                lock (_sync)
                                {
                                    IsPlaying = false;
                                    IsPaused = false;
                                }
                                PlaybackCompleted?.Invoke();
                            }
                            break;
                        }
                    }
                    catch (COMException ex) when (ex.ErrorCode == AUDCLNT_E_DEVICE_INVALIDATED || ex.ErrorCode == AUDCLNT_E_RESOURCES_INVALIDATED)
                    {
                        device?.Dispose();
                        device = null;
                        Thread.Sleep(200);
                        continue;
                    }

                    ct.WaitHandle.WaitOne(10);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (IsGenerationCurrent(generation, ct))
                {
                    lock (_sync) { IsPlaying = false; IsPaused = false; }
                    PlaybackFailed?.Invoke(ex.Message);
                }
            }
            finally
            {
                try { device?.Dispose(); } catch { }
                try { decoder?.Dispose(); } catch { }
                if (needUninit)
                {
                    try { CoUninitialize(); } catch { }
                }
            }
        }

        private static void ApplyGainInPlace(short[] pcm, int length, float gain)
        {
            const double kneeStart = 28000.0;
            const double maxVal = 32767.0;
            const double headroom = maxVal - kneeStart;

            for (int i = 0; i < length; i++)
            {
                double v = pcm[i] * (double)gain;
                double abs = Math.Abs(v);
                if (abs > kneeStart)
                {
                    double over = abs - kneeStart;
                    double compressed = kneeStart + headroom * (over / (over + headroom));
                    v = v >= 0 ? compressed : -compressed;
                }
                if (v > 32767.0) v = 32767.0;
                else if (v < -32768.0) v = -32768.0;
                pcm[i] = (short)v;
            }
        }

        private void StopFeedWorker()
        {
            CancellationTokenSource cts;
            Thread thread;
            lock (_sync)
            {
                _generation++;
                cts = _feedCts;
                thread = _feedThread;
                _feedCts = null;
                _feedThread = null;
            }

            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
            if (thread != null && thread != Thread.CurrentThread)
                thread.Join();
            cts?.Dispose();
        }

        public void Close()
        {
            Stop();
            lock (_sync)
            {
                _filePath = null;
                _negotiatedFormat = null;
                _totalDurationMs = 0;
                IsLoaded = false;
            }
        }

        public void Dispose() => Close();
    }

    public enum PlayMode { RepeatAll, RepeatOne, Shuffle }

    public class PlaybackController : IDisposable
    {
        private readonly List<TrackInfo> _playlist;
        private readonly AudioNormalizer _normalizer;
        private readonly MutualAudioEffectCoordinator _effectCoordinator;
        private readonly AudioEffectPipeline _effectPipeline;
        private readonly WasapiPlayer _player = new WasapiPlayer();
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 100 };
        private readonly Random _rng = new Random();
        private readonly SynchronizationContext _syncCtx;

        private CancellationTokenSource _loadCts;
        private int _index = -1;
        private int _loadGeneration;

        public PlayMode Mode { get; set; } = PlayMode.RepeatAll;
        public int CurrentIndex => _index;
        public bool IsPlaying => _player.IsPlaying;
        public bool IsPaused => _player.IsPaused;
        public long TotalDurationMs => _player.TotalDurationMs;
        public MutualAudioEffectCoordinator EffectCoordinator => _effectCoordinator;
        public float Volume
        {
            get => _player.Volume;
            set => _player.Volume = value;
        }

        public event Action<TrackInfo> TrackChanged;
        public event Action<bool> PlayStateChanged;
        public event Action<long, long> ProgressChanged;
        public event Action<string> StatusMessage;

        public PlaybackController(List<TrackInfo> playlist, AudioNormalizer normalizer, MutualAudioEffectCoordinator effectCoordinator = null)
        {
            _playlist = playlist;
            _normalizer = normalizer;
            _effectCoordinator = effectCoordinator ?? new MutualAudioEffectCoordinator();
            _effectPipeline = new AudioEffectPipeline(_effectCoordinator);
            _syncCtx = SynchronizationContext.Current;
            _timer.Tick += OnTick;
            _player.PlaybackCompleted += () =>
            {
                int gen = _loadGeneration;
                RunOnUi(() =>
                {
                    if (gen == _loadGeneration) OnTrackCompleted();
                });
            };
            _player.PlaybackFailed += msg =>
            {
                int gen = _loadGeneration;
                RunOnUi(() =>
                {
                    if (gen != _loadGeneration) return;
                    _timer.Stop();
                    PlayStateChanged?.Invoke(false);
                    StatusMessage?.Invoke(I18n.PlayFailed(msg));
                });
            };
        }

        public long GetCurrentPositionMs() => _player.GetPositionMs();

        private void RunOnUi(Action action)
        {
            if (_syncCtx != null) _syncCtx.Post(_ => action(), null);
            else action();
        }

        public async void PlayAt(int index)
        {
            if (index < 0 || index >= _playlist.Count) return;

            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;
            int gen = ++_loadGeneration;

            _timer.Stop();
            _player.Stop();

            _index = index;
            var track = _playlist[index];
            _effectCoordinator.SetCurrentTrackExtension(track.FilePath);
            TrackChanged?.Invoke(track);
            PlayStateChanged?.Invoke(false);
            ProgressChanged?.Invoke(0, 0);
            StatusMessage?.Invoke(I18n.DecodingStatus(track.DisplayTitle));

            try
            {
                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    _player.StartStream(track.FilePath, _normalizer, (srcRate, srcBits, srcBr, outRate, outCh, gain) =>
                    {
                        if (srcRate > 0) track.SourceSampleRate = srcRate;
                        if (srcBits > 0) track.SourceBitsPerSample = srcBits;
                        if (srcBr > 0) track.SourceBitrateKbps = srcBr;
                        track.SampleRate = outRate > 0 ? outRate : srcRate;
                        track.Channels = outCh;
                        track.BitsPerSample = srcBits > 0 ? srcBits : 16;
                        track.AppliedGain = gain;
                    }, _effectPipeline);
                }, ct);

                if (ct.IsCancellationRequested || gen != _loadGeneration) return;

                track.SampleRate = _player.ActiveSampleRate;
                track.Channels = _player.ActiveChannels;
                track.AppliedGain = _player.ActiveGain;

                TrackChanged?.Invoke(track);
                PlayStateChanged?.Invoke(true);
                ProgressChanged?.Invoke(0, _player.TotalDurationMs);
                StatusMessage?.Invoke(I18n.PlayingStatus(
                    track.DisplayTitle,
                    track.Extension.TrimStart('.').ToUpperInvariant(),
                    _player.ActiveSampleRate,
                    track.SourceBitsPerSample > 0 ? track.SourceBitsPerSample : 16,
                    _player.ActiveChannels,
                    _player.ActiveGain,
                    track.IsHiRes));
                _timer.Start();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (gen == _loadGeneration)
                {
                    PlayStateChanged?.Invoke(false);
                    StatusMessage?.Invoke(I18n.PlayFailed(ex.Message));
                }
            }
        }

        public void TogglePlayPause()
        {
            if (_playlist.Count == 0) return;
            if (_index < 0) { PlayAt(0); return; }

            if (_player.IsPlaying)
            {
                _player.Pause();
                _timer.Stop();
                PlayStateChanged?.Invoke(false);
            }
            else if (_player.IsPaused)
            {
                try
                {
                    _player.PlayOrResume();
                    _timer.Start();
                    PlayStateChanged?.Invoke(true);
                }
                catch (Exception ex)
                {
                    StatusMessage?.Invoke(I18n.PlayFailed(ex.Message));
                }
            }
            else
            {
                try
                {
                    _player.PlayOrResume();
                    _timer.Start();
                    PlayStateChanged?.Invoke(true);
                }
                catch
                {
                    PlayAt(_index);
                }
            }
        }

        public void Stop()
        {
            _loadCts?.Cancel();
            _loadGeneration++;
            _timer.Stop();
            _player.Stop();
            PlayStateChanged?.Invoke(false);
            ProgressChanged?.Invoke(0, 0);
        }

        public void Next(bool autoAdvance = false)
        {
            if (_playlist.Count == 0) return;

            if (autoAdvance && Mode == PlayMode.RepeatOne && _index >= 0 && _index < _playlist.Count)
            {
                PlayAt(_index);
                return;
            }

            if (Mode == PlayMode.Shuffle && _playlist.Count > 1)
            {
                int next;
                do { next = _rng.Next(_playlist.Count); } while (next == _index);
                PlayAt(next);
                return;
            }

            int target = _index < 0 ? 0 : (_index + 1) % _playlist.Count;
            PlayAt(target);
        }

        public void Previous()
        {
            if (_playlist.Count == 0) return;

            if (_player.IsLoaded && _player.GetPositionMs() > 3000)
            {
                SeekTo(0);
                return;
            }

            int target = _index < 0 ? 0 : (_index - 1 + _playlist.Count) % _playlist.Count;
            PlayAt(target);
        }

        public void SeekTo(long ms)
        {
            if (!_player.IsLoaded) return;
            try
            {
                _player.SeekMs(ms);
            }
            catch (Exception ex)
            {
                _timer.Stop();
                PlayStateChanged?.Invoke(false);
                StatusMessage?.Invoke(I18n.SeekFailed(ex.Message));
                return;
            }
            ProgressChanged?.Invoke(_player.GetPositionMs(), _player.TotalDurationMs);
        }

        public PlayMode CycleMode()
        {
            Mode = Mode == PlayMode.RepeatAll ? PlayMode.RepeatOne
                 : Mode == PlayMode.RepeatOne ? PlayMode.Shuffle
                 : PlayMode.RepeatAll;
            return Mode;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (!_player.IsLoaded) return;
            ProgressChanged?.Invoke(_player.GetPositionMs(), _player.TotalDurationMs);
        }

        private void OnTrackCompleted()
        {
            Next(autoAdvance: true);
        }

        public void Dispose()
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _timer.Stop();
            _timer.Dispose();
            _player.Dispose();
        }
    }

    public class SkeuoButton : Control
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public SkeuoIcon Icon { get; set; } = SkeuoIcon.None;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsActive { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool CircularRing { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool LargeTransportIcon { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ThemeEngine Theme { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float CornerRadius { get; set; } = 8f;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Caption { get; set; }

        private bool _hover, _down;

        public SkeuoButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                   | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme?.Palette;
            if (p == null) { e.Graphics.Clear(BackColor); return; }

            var mainForm = FindForm() as MainForm;
            bool drewGlass = mainForm != null && mainForm.TryDrawGlassForControl(this, e.Graphics, ClientRectangle);
            if (!drewGlass)
                e.Graphics.Clear(BackColor);

            var r = new Rectangle(2, 2, Math.Max(4, Width - 4), Math.Max(4, Height - 4));
            if (r.Width <= 4 || r.Height <= 4) return;

            if (drewGlass && IsActive)
            {
                using var activePill = ColorUtil.RoundRect(r, CircularRing ? Math.Min(r.Width, r.Height) / 2f : CornerRadius);
                Color softTint = p.IsDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(36, 255, 255, 255);
                using var softBrush = new SolidBrush(softTint);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillPath(softBrush, activePill);
            }

            SkeuomorphicRenderer.DrawWalkmanButton(e.Graphics, r, p, _hover, _down, IsActive, CircularRing, CornerRadius);
            SkeuomorphicRenderer.DrawIcon(e.Graphics, r, Icon, p, _down, IsActive, LargeTransportIcon);

            if (!string.IsNullOrEmpty(Caption) && Icon == SkeuoIcon.None)
            {
                using var fg = new SolidBrush(IsActive ? p.TextPrimary : p.TextSecondary);
                using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                e.Graphics.DrawString(Caption, Font, fg, r, fmt);
            }
        }
    }

    public class SkeuoSlider : Control
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ThemeEngine Theme { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public long Maximum { get; set; } = 100;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public long Value { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int TrackThickness { get; set; } = 2;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int KnobRadius { get; set; } = 6;
        public bool IsDragging { get; private set; }
        public event Action<long> ValueSubmitted;
        public event Action<long> ValueScrubbing;

        public SkeuoSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                   | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Height = 20;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                IsDragging = true;
                UpdateFromX(e.X, submit: false);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (IsDragging) UpdateFromX(e.X, submit: false);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (IsDragging)
            {
                IsDragging = false;
                UpdateFromX(e.X, submit: true);
            }
            base.OnMouseUp(e);
        }

        private void UpdateFromX(int x, bool submit)
        {
            if (Maximum <= 0) return;
            int pad = Math.Max(6, KnobRadius + 2);
            int usable = Math.Max(1, Width - pad * 2);
            double ratio = Math.Max(0.0, Math.Min(1.0, (x - pad) / (double)usable));
            long v = (long)Math.Round(ratio * Maximum);
            Value = Math.Max(0, Math.Min(Maximum, v));
            Invalidate();

            if (submit) ValueSubmitted?.Invoke(Value);
            else ValueScrubbing?.Invoke(Value);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme?.Palette;
            if (p == null) { e.Graphics.Clear(BackColor); return; }

            var mainForm = FindForm() as MainForm;
            bool drewGlass = mainForm != null && mainForm.TryDrawGlassForControl(this, e.Graphics, ClientRectangle);
            if (!drewGlass)
                e.Graphics.Clear(BackColor);

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            int pad = Math.Max(6, KnobRadius + 2);
            int cy = Height / 2;
            int th = Math.Max(2, TrackThickness);
            var track = new Rectangle(pad, cy - th / 2, Math.Max(4, Width - pad * 2), th);
            if (track.Width <= 4) return;

            Color trackCol = drewGlass
                ? (p.IsDark ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(85, 30, 32, 38))
                : p.ProgressTrack;
            Color activeCol = drewGlass
                ? (p.IsDark ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(225, 28, 30, 36))
                : p.TextPrimary;

            using (var tb = new SolidBrush(trackCol))
                e.Graphics.FillRectangle(tb, track);

            double ratio = Maximum <= 0 ? 0 : Math.Max(0.0, Math.Min(1.0, Value / (double)Maximum));
            int fillW = (int)Math.Round(track.Width * ratio);
            if (fillW > 0)
            {
                var fill = new Rectangle(track.X, track.Y, fillW, track.Height);
                using var fb = new SolidBrush(activeCol);
                e.Graphics.FillRectangle(fb, fill);
            }

            int knobX = track.X + fillW;
            int kd = KnobRadius * 2;
            var knob = new Rectangle(knobX - KnobRadius, cy - KnobRadius, kd, kd);
            using var kb = new SolidBrush(activeCol);
            e.Graphics.FillEllipse(kb, knob);
            if (drewGlass)
            {
                using var rim = new Pen(p.IsDark ? Color.FromArgb(140, 20, 20, 24) : Color.FromArgb(210, 255, 255, 255), 1f);
                e.Graphics.DrawEllipse(rim, knob);
            }
        }
    }

    /// <summary>
    /// 完全 GDI+ 自绘的歌曲列表：条目、选中/悬停、滚轮、鼠标与键盘导航，连同滚动条（轨道/滑块/箭头）全部自绘，不依赖 ListBox 原生滚动条。
    /// </summary>
    public class SkeuoPlaylistList : Control
    {
        private const int ItemHeight = 52;
        private const int ScrollbarWidth = 12;
        private const int ArrowHeight = 12;
        private const int ThumbMinHeight = 20;

        private readonly List<TrackInfo> _items = new List<TrackInfo>();
        private int _selectedIndex = -1;
        private int _currentIndex = -1;
        private int _hoverIndex = -1;
        private int _scrollOffset;
        private bool _thumbDragging;
        private int _thumbDragOffset;
        private bool _suspendUpdate;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ThemeEngine Theme { get; set; }

        public int Count => _items.Count;
        public TrackInfo this[int index] => _items[index];

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                int clamped = ClampIndex(value);
                if (_selectedIndex == clamped) return;
                _selectedIndex = clamped;
                EnsureVisible(clamped);
                Invalidate();
            }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int CurrentIndex
        {
            get => _currentIndex;
            set
            {
                int clamped = ClampIndex(value);
                if (_currentIndex == clamped) return;
                _currentIndex = clamped;
                Invalidate();
            }
        }

        public event Action ItemDoubleClick;

        public SkeuoPlaylistList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                   | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            Cursor = Cursors.Default;
        }

        private int ClampIndex(int i)
        {
            if (_items.Count == 0) return -1;
            if (i < 0) return -1;
            if (i >= _items.Count) return _items.Count - 1;
            return i;
        }

        public void Add(TrackInfo item)
        {
            if (item == null) return;
            _items.Add(item);
            if (_selectedIndex < 0) _selectedIndex = 0;
            if (!_suspendUpdate) Invalidate();
        }

        public void ClearItems()
        {
            _items.Clear();
            _selectedIndex = -1;
            _currentIndex = -1;
            _hoverIndex = -1;
            _scrollOffset = 0;
            if (!_suspendUpdate) Invalidate();
        }

        public void BeginUpdate() => _suspendUpdate = true;

        public void EndUpdate()
        {
            _suspendUpdate = false;
            Invalidate();
        }

        private int ContentWidth => Math.Max(0, Width - ScrollbarWidth);

        private int MaxScroll => Math.Max(0, _items.Count * ItemHeight - Height);

        private void EnsureVisible(int index)
        {
            if (index < 0) return;
            int top = index * ItemHeight;
            int bottom = top + ItemHeight;
            if (top < _scrollOffset) _scrollOffset = top;
            else if (bottom > _scrollOffset + Height) _scrollOffset = bottom - Height;
            _scrollOffset = Math.Max(0, Math.Min(MaxScroll, _scrollOffset));
        }

        private int ItemAtPoint(int x, int y)
        {
            if (x < 0 || x >= ContentWidth || y < 0 || Height <= 0) return -1;
            int index = (y + _scrollOffset) / ItemHeight;
            if (index < 0 || index >= _items.Count) return -1;
            return index;
        }

        private Rectangle BarRect() => new Rectangle(Width - ScrollbarWidth, 0, ScrollbarWidth, Height);

        private Rectangle TrackRect()
        {
            var bar = BarRect();
            return new Rectangle(bar.X, bar.Y + ArrowHeight, bar.Width, Math.Max(0, bar.Height - ArrowHeight * 2));
        }

        private Rectangle UpArrowRect() => new Rectangle(Width - ScrollbarWidth, 0, ScrollbarWidth, ArrowHeight);

        private Rectangle DownArrowRect() => new Rectangle(Width - ScrollbarWidth, Height - ArrowHeight, ScrollbarWidth, ArrowHeight);

        private Rectangle ThumbRect()
        {
            var track = TrackRect();
            if (track.Height <= 0 || _items.Count == 0) return Rectangle.Empty;
            int visible = Math.Max(1, Height / ItemHeight);
            int thumbH = (int)Math.Round(track.Height * visible / (double)_items.Count);
            thumbH = Math.Max(ThumbMinHeight, Math.Min(track.Height, thumbH));
            int thumbTop = track.Y + (int)Math.Round((track.Height - thumbH) * (_scrollOffset / (double)Math.Max(1, MaxScroll)));
            thumbTop = Math.Max(track.Y, Math.Min(track.Bottom - thumbH, thumbTop));
            return new Rectangle(track.X, thumbTop, track.Width, thumbH);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                var up = UpArrowRect();
                var down = DownArrowRect();
                var thumb = ThumbRect();
                var track = TrackRect();

                if (up.Contains(e.Location))
                {
                    _scrollOffset = Math.Max(0, _scrollOffset - ItemHeight);
                    Invalidate();
                }
                else if (down.Contains(e.Location))
                {
                    _scrollOffset = Math.Min(MaxScroll, _scrollOffset + ItemHeight);
                    Invalidate();
                }
                else if (!thumb.IsEmpty && thumb.Contains(e.Location))
                {
                    _thumbDragging = true;
                    _thumbDragOffset = e.Y - thumb.Top;
                    Capture = true;
                }
                else if (track.Contains(e.Location))
                {
                    int visible = Math.Max(1, Height / ItemHeight);
                    if (e.Y < thumb.Top) _scrollOffset -= visible * ItemHeight;
                    else _scrollOffset += visible * ItemHeight;
                    _scrollOffset = Math.Max(0, Math.Min(MaxScroll, _scrollOffset));
                    Invalidate();
                }
                else
                {
                    int idx = ItemAtPoint(e.X, e.Y);
                    if (idx >= 0) SelectedIndex = idx;
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_thumbDragging)
            {
                var track = TrackRect();
                var thumb = ThumbRect();
                if (track.Height > 0 && thumb.Height > 0)
                {
                    int thumbTop = e.Y - _thumbDragOffset;
                    thumbTop = Math.Max(track.Y, Math.Min(track.Bottom - thumb.Height, thumbTop));
                    double ratio = (track.Height - thumb.Height) <= 0 ? 0 : (thumbTop - track.Y) / (double)(track.Height - thumb.Height);
                    _scrollOffset = (int)Math.Round(ratio * MaxScroll);
                    _scrollOffset = Math.Max(0, Math.Min(MaxScroll, _scrollOffset));
                    Invalidate();
                }
            }
            else
            {
                int idx = ItemAtPoint(e.X, e.Y);
                if (idx != _hoverIndex)
                {
                    _hoverIndex = idx;
                    Invalidate();
                }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _thumbDragging = false;
                Capture = false;
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int lines = Math.Max(1, SystemInformation.MouseWheelScrollLines);
            int step = ItemHeight * lines;
            if (e.Delta > 0) _scrollOffset -= step;
            else _scrollOffset += step;
            _scrollOffset = Math.Max(0, Math.Min(MaxScroll, _scrollOffset));
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (_selectedIndex >= 0) ItemDoubleClick?.Invoke();
            base.OnMouseDoubleClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Up:
                    if (_selectedIndex > 0) SelectedIndex = _selectedIndex - 1;
                    e.Handled = true;
                    break;
                case Keys.Down:
                    if (_selectedIndex < _items.Count - 1) SelectedIndex = _selectedIndex + 1;
                    e.Handled = true;
                    break;
                case Keys.Enter:
                    if (_selectedIndex >= 0) ItemDoubleClick?.Invoke();
                    e.Handled = true;
                    break;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme?.Palette;
            Graphics g = e.Graphics;
            if (p == null) { g.Clear(BackColor); return; }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            using (var bg = new SolidBrush(p.PanelBg))
                g.FillRectangle(bg, ClientRectangle);

            int contentW = ContentWidth;
            if (contentW <= 0) { PaintScrollbar(g, p); return; }

            int first = Math.Max(0, Math.Min(_items.Count - 1, _scrollOffset / ItemHeight));
            int visible = Math.Max(1, Height / ItemHeight + 1);

            var oldClip = g.Clip;
            g.SetClip(new Rectangle(0, 0, contentW, Height));

            for (int i = first; i < Math.Min(_items.Count, first + visible); i++)
            {
                var itemRect = new Rectangle(0, i * ItemHeight - _scrollOffset, contentW, ItemHeight);
                if (itemRect.Bottom <= 0 || itemRect.Top >= Height) continue;

                bool selected = i == _selectedIndex;
                bool current = i == _currentIndex;
                bool hover = i == _hoverIndex && !selected;

                Color bgCol = selected
                    ? p.ListSelectedBg
                    : (hover ? ColorUtil.Lighten(p.PanelBg, p.IsDark ? 0.08f : 0.06f) : p.PanelBg);
                using (var ib = new SolidBrush(bgCol))
                    g.FillRectangle(ib, itemRect);

                if (current || selected)
                {
                    using var bar = new SolidBrush(p.TextPrimary);
                    g.FillRectangle(bar, itemRect.X, itemRect.Y + 8, 3, itemRect.Height - 16);
                }

                var titleRect = new Rectangle(itemRect.X + 16, itemRect.Y + 7, Math.Max(20, itemRect.Width - 32), 20);
                var subRect = new Rectangle(itemRect.X + 16, itemRect.Y + 28, Math.Max(20, itemRect.Width - 32), 18);
                var t = _items[i];

                using (var titleFont = new Font("Microsoft YaHei UI", 9.8f, (current || selected) ? FontStyle.Bold : FontStyle.Regular))
                using (var tb = new SolidBrush((current || selected) ? p.TextPrimary : Color.FromArgb(220, p.TextPrimary)))
                using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(t.DisplayTitle, titleFont, tb, titleRect, sf);

                string sub = t.DisplayArtist;
                if (!string.IsNullOrWhiteSpace(t.Album)) sub += " · " + t.Album;
                sub += "  [" + t.Extension.TrimStart('.').ToUpperInvariant() + "]";
                if (t.IsHiRes) sub += " · Hi-Res";

                using (var subFont = new Font("Microsoft YaHei UI", 8.2f))
                using (var sb = new SolidBrush(p.TextSecondary))
                using (var sf2 = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(sub, subFont, sb, subRect, sf2);

                using (var line = new Pen(Color.FromArgb(24, p.TextMuted), 1f))
                    g.DrawLine(line, itemRect.X + 16, itemRect.Bottom - 1, itemRect.Right - 16, itemRect.Bottom - 1);
            }

            g.Clip = oldClip;
            PaintScrollbar(g, p);
        }

        private void PaintScrollbar(Graphics g, ThemePalette p)
        {
            var bar = BarRect();
            if (bar.Width <= 0 || bar.Height <= 0) return;

            using (var trackBrush = new SolidBrush(p.IsDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0)))
                g.FillRectangle(trackBrush, TrackRect());

            if (_items.Count == 0) return;

            var thumb = ThumbRect();
            if (thumb.IsEmpty) return;

            Color thumbCol = p.IsDark ? Color.FromArgb(120, 255, 255, 255) : Color.FromArgb(70, 60, 64);
            using (var thumbPath = ColorUtil.RoundRect(thumb, 3f))
            using (var tb = new SolidBrush(thumbCol))
                g.FillPath(tb, thumbPath);

            var up = UpArrowRect();
            var down = DownArrowRect();
            Color arrowCol = p.IsDark ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(90, 60, 64);
            using var ap = new Pen(arrowCol, 1.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };

            var upTip = new PointF(up.X + up.Width / 2f, up.Y + 4f);
            var upL = new PointF(up.X + 3f, up.Bottom - 3f);
            var upR = new PointF(up.Right - 3f, up.Bottom - 3f);
            g.DrawLine(ap, upL, upTip);
            g.DrawLine(ap, upTip, upR);

            var downTip = new PointF(down.X + down.Width / 2f, down.Bottom - 4f);
            var downL = new PointF(down.X + 3f, down.Y + 3f);
            var downR = new PointF(down.Right - 3f, down.Y + 3f);
            g.DrawLine(ap, downL, downTip);
            g.DrawLine(ap, downTip, downR);
        }
    }

    public class MainForm : Form
    {
        private readonly ThemeEngine _theme = new ThemeEngine();
        private readonly LibraryManager _library = new LibraryManager();
        private readonly AudioNormalizer _normalizer = new AudioNormalizer();
        private readonly MutualAudioEffectCoordinator _effectCoordinator = new MutualAudioEffectCoordinator();
        private readonly List<TrackInfo> _playlist = new List<TrackInfo>();
        private readonly PlaybackController _controller;
        private readonly ToolTip _tip = new ToolTip();
        private readonly System.Windows.Forms.Timer _reelTimer = new System.Windows.Forms.Timer { Interval = 33 };
        private readonly Stopwatch _reelStopwatch = new Stopwatch();
        private readonly AppSettings _settings;

        private Panel _topBar, _bottomBar, _drawerPanel;
        private BufferedPanel _stagePanel;
        private Label _lblDrawerTitle;
        private CassetteReelControl _upperReel, _lowerReel;
        private SkeuoPlaylistList _list;
        private SkeuoButton _btnOpenFolder, _btnPickImage, _btnAutoColor, _btnTheme, _btnCassetteMode, _btnVinylEffect, _btnLosslessRestore, _btnLang, _btnPlaylistDrawer;
        private SkeuoButton _btnMode, _btnPrev, _btnPlay, _btnNext, _btnFav;
        private SkeuoSlider _progress, _volumeSlider;
        private Label _lblTimeCur, _lblTrackIndex, _lblTimeTotal;

        private TrackInfo _activeTrack;
        private Image _currentCover;
        private bool _ownsCurrentCover;
        private bool _drawerOpen;
        private bool _cassetteMode;
        private PlayerThemeMode _themeMode = PlayerThemeMode.Default;
        private float _reelAngleDeg;
        private float _reelVelocity;
        // CD / 黑胶旋转体惯性状态
        private float _discAngleDeg;
        private float _discVelocity;
        // 唱臂 / 循迹位置（0=外沿，1=内圈），带阻尼趋近目标
        private float _armPos;
        private float _armTarget;
        // 唱臂抬起量（0=落针，1=抬臂悬空），选曲移动时抬起、就位后阻尼落针
        private float _armLift;
        private float _progressRatio;
        private long _lastReelTickMs;
        private readonly HashSet<string> _favorites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly LiquidGlassEngine _glass;
        private SkeuoButton _btnGlass;
        private bool _glassEnabled;

        private Bitmap _cassetteCache;
        private string _cassetteCacheKey;
        private Icon _formIcon;

        public MainForm()
        {
            _settings = AppSettings.Load();
            I18n.Current = _settings.Language;

            _controller = new PlaybackController(_playlist, _normalizer, _effectCoordinator);

            Text = I18n.AppTitle();
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(490, 820);
            MinimumSize = new Size(410, 640);
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            ApplyWindowIcon();

            _glass = new LiquidGlassEngine(this);
            _glass.BackdropUpdated += () => { try { if (_glassEnabled) InvalidateGlassSurfaces(); } catch { } };

            BuildUI();
            WireEvents();
            ApplyLoadedSettings();
            ApplyTheme();
            ApplyLanguage();
        
            // [v3_anti_flicker]
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            try
            {
                var prop = typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                foreach (var ctl in new Control[] { _topBar, _stagePanel, _bottomBar, _drawerPanel })
                {
                    prop?.SetValue(ctl, true, null);
                }
            }
            catch { }
        
            // [v5_anti_flicker]
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            try
            {
                var prop = typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                foreach (var ctl in new Control[] { _topBar, _stagePanel, _bottomBar, _drawerPanel })
                {
                    prop?.SetValue(ctl, true, null);
                }
            }
            catch { }
        }

        private void ApplyWindowIcon()
        {
            try
            {
                Icon nextIcon = LoadConfiguredOrAssociatedIcoIcon() ?? CreateWalkmanAppIcon();
                if (nextIcon != null)
                {
                    this.Icon = nextIcon;
                    Icon old = _formIcon;
                    _formIcon = nextIcon;
                    if (old != null)
                    {
                        try { old.Dispose(); } catch { }
                    }
                }
            }
            catch { }
        }

        private static Icon LoadConfiguredOrAssociatedIcoIcon()
        {
            try
            {
                string icoPath = Path.Combine(AppContext.BaseDirectory, "walkman_w.ico");
                if (File.Exists(icoPath))
                {
                    using var fs = new FileStream(icoPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var loaded = new Icon(fs);
                    return (Icon)loaded.Clone();
                }
            }
            catch { }

            try
            {
                string exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                {
                  var assoc = Icon.ExtractAssociatedIcon(exePath);
if (assoc != null)
{
    using (assoc)
        return (Icon)assoc.Clone();
}
                }
            }
            catch { }

            return null;
        }

        private static Icon CreateWalkmanAppIcon()
        {
            using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using var bodyPath = ColorUtil.RoundRect(new RectangleF(3f, 2f, 26f, 28f), 5f);
                using var bodyBrush = new LinearGradientBrush(
                    new RectangleF(3f, 2f, 26f, 28f),
                    Color.FromArgb(46, 48, 54),
                    Color.FromArgb(18, 19, 22),
                    45f);
                using var borderPen = new Pen(Color.FromArgb(220, 210, 175, 92), 1.5f);
                g.FillPath(bodyBrush, bodyPath);
                g.DrawPath(borderPen, bodyPath);

                using var discBrush = new SolidBrush(Color.FromArgb(14, 15, 17));
                using var groovePen = new Pen(Color.FromArgb(95, 255, 255, 255), 1f);
                g.FillEllipse(discBrush, 7f, 6f, 18f, 18f);
                g.DrawEllipse(groovePen, 10f, 9f, 12f, 12f);

                using var hubBrush = new SolidBrush(Color.FromArgb(238, 198, 92));
                using var centerHole = new SolidBrush(Color.FromArgb(18, 19, 22));
                g.FillEllipse(hubBrush, 13f, 12f, 6f, 6f);
                g.FillEllipse(centerHole, 14.8f, 13.8f, 2.4f, 2.4f);

                using var playBrush = new SolidBrush(Color.FromArgb(245, 245, 247));
                g.FillPolygon(playBrush, new[]
                {
                    new PointF(19.5f, 24.5f),
                    new PointF(25.5f, 27.2f),
                    new PointF(19.5f, 29.8f)
                });
            }

            IntPtr hIcon = bmp.GetHicon();
            if (hIcon == IntPtr.Zero) return null;
            using var temp = Icon.FromHandle(hIcon);
            Icon cloned = (Icon)temp.Clone();
            DestroyIconHandle(hIcon);
            return cloned;
        }

        [DllImport("user32.dll", EntryPoint = "DestroyIcon", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIconHandle(IntPtr hIcon);

        private void ApplyLoadedSettings()
        {
            _theme.AutoCoverAccent = _settings.AutoCoverAccent;
            _btnAutoColor.IsActive = _theme.AutoCoverAccent;
            _theme.SetDark(_settings.IsDark);

            float vol = Math.Max(0f, Math.Min(1f, _settings.Volume));
            _controller.Volume = vol;
            _volumeSlider.Value = (int)Math.Round(vol * 100f);

            _controller.Mode = _settings.Mode;
            UpdateModeButtonVisual();

            _effectCoordinator.SetEffectMode(_settings.EffectMode);
            SyncEffectButtonsVisual();

            if (!string.IsNullOrWhiteSpace(_settings.LastFolder))
                _library.LastFolder = _settings.LastFolder;

            _favorites.Clear();
            foreach (string f in _settings.Favorites)
            {
                if (!string.IsNullOrWhiteSpace(f))
                    _favorites.Add(f.Trim());
            }
            SyncFavoriteButton();

            _glassEnabled = _settings.GlassEnabled;
            _btnGlass.IsActive = _glassEnabled;
            if (_glassEnabled)
            {
                _glass.Enable();
                InvalidateGlassSurfaces();
            }

            _themeMode = ParseThemeMode(_settings.ThemeMode, _settings.CassetteMode);
            _cassetteMode = _themeMode == PlayerThemeMode.Cassette;
            _btnCassetteMode.IsActive = _cassetteMode;
            _tip.SetToolTip(_btnCassetteMode, ThemeModeTooltip());
            LayoutCassetteReels();
        }

        private static PlayerThemeMode ParseThemeMode(string raw, bool legacyCassette)
        {
            if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse(raw, true, out PlayerThemeMode parsed))
                return parsed;
            return legacyCassette ? PlayerThemeMode.Cassette : PlayerThemeMode.Default;
        }

        private void SaveSettings()
        {
            _settings.IsDark = _theme.IsDark;
            _settings.AutoCoverAccent = _theme.AutoCoverAccent;
            _settings.Volume = _controller.Volume;
            _settings.Mode = _controller.Mode;
            _settings.GlassEnabled = _glassEnabled;
            _settings.EffectMode = _effectCoordinator.CurrentMode;
            _settings.CassetteMode = _cassetteMode;
            _settings.ThemeMode = _themeMode.ToString();
            _settings.LastFolder = _library.LastFolder ?? string.Empty;
            _settings.Language = I18n.Current;

            _settings.Favorites.Clear();
            foreach (string f in _favorites)
                _settings.Favorites.Add(f);

            _settings.Save();
        }

        private void InvalidateCassetteCache()
        {
            _cassetteCacheKey = null;
        }

        private void BuildUI()
        {
            _topBar     = new Panel { Dock = DockStyle.Top, Height = 56 };
            _bottomBar  = new Panel { Dock = DockStyle.Bottom, Height = 192 };
            _stagePanel = new BufferedPanel { Dock = DockStyle.Fill };
            _stagePanel.Paint += StagePanel_Paint;

            _upperReel = new CassetteReelControl { Visible = false };
            _lowerReel = new CassetteReelControl { Visible = false };
            _stagePanel.Controls.Add(_upperReel);
            _stagePanel.Controls.Add(_lowerReel);

            _drawerPanel = new Panel { Dock = DockStyle.Right, Width = 286, Visible = false };
            var drawerHeader = new Panel { Dock = DockStyle.Top, Height = 36 };
            _lblDrawerTitle = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(14, 0, 0, 0),
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                Text = I18n.DrawerTitle()
            };
            drawerHeader.Controls.Add(_lblDrawerTitle);

            _list = new SkeuoPlaylistList
            {
                Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            _drawerPanel.Controls.Add(_list);
            _drawerPanel.Controls.Add(drawerHeader);

            _btnOpenFolder     = new SkeuoButton { Icon = SkeuoIcon.Folder,         Size = new Size(34, 34), CornerRadius = 8f };
            _btnPickImage      = new SkeuoButton { Icon = SkeuoIcon.Palette,        Size = new Size(34, 34), CornerRadius = 8f };
            _btnAutoColor      = new SkeuoButton { Icon = SkeuoIcon.AutoColor,      Size = new Size(34, 34), CornerRadius = 8f, IsActive = false };
            _btnTheme          = new SkeuoButton { Icon = SkeuoIcon.SunMoon,        Size = new Size(34, 34), CornerRadius = 8f };
            _btnCassetteMode   = new SkeuoButton { Icon = SkeuoIcon.CassetteMode,   Size = new Size(34, 34), CornerRadius = 8f, IsActive = false };
            _btnVinylEffect    = new SkeuoButton { Icon = SkeuoIcon.VinylDisc,      Size = new Size(34, 34), CornerRadius = 8f, IsActive = false };
            _btnLosslessRestore= new SkeuoButton { Icon = SkeuoIcon.LosslessRestore,Size = new Size(34, 34), CornerRadius = 8f, IsActive = false };
            _btnGlass          = new SkeuoButton { Icon = SkeuoIcon.Glass,      Size = new Size(34, 34), CornerRadius = 8f, IsActive = false };
            _btnLang           = new SkeuoButton { Icon = SkeuoIcon.None,           Size = new Size(34, 34), CornerRadius = 8f, Caption = I18n.CycleLanguageLabel(), Font = new Font("Segoe UI", 8.2f, FontStyle.Bold) };
            _btnPlaylistDrawer = new SkeuoButton { Icon = SkeuoIcon.PlaylistDrawer, Size = new Size(34, 34), CornerRadius = 8f };

            _topBar.Controls.AddRange(new Control[]
            {
                _btnOpenFolder, _btnPickImage, _btnAutoColor, _btnTheme, _btnCassetteMode,
                _btnVinylEffect, _btnLosslessRestore, _btnGlass, _btnLang, _btnPlaylistDrawer
            });

            _lblTimeCur = new Label
            {
                Size = new Size(52, 20),
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 9f),
                Text = "00:00"
            };
            _lblTrackIndex = new Label
            {
                Size = new Size(92, 20),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 8.5f),
                Text = "0/0"
            };
            _lblTimeTotal = new Label
            {
                Size = new Size(52, 20),
                TextAlign = ContentAlignment.MiddleRight,
                Font = new Font("Segoe UI", 9f),
                Text = "00:00"
            };

            _progress = new SkeuoSlider
            {
                Height = 18,
                Maximum = 1000,
                Value = 0,
                TrackThickness = 2,
                KnobRadius = 6
            };

            _btnMode = new SkeuoButton { Icon = SkeuoIcon.RepeatAll,   Size = new Size(38, 38), CornerRadius = 8f };
            _btnPrev = new SkeuoButton { Icon = SkeuoIcon.Prev,        Size = new Size(54, 54), CircularRing = true, LargeTransportIcon = true };
            _btnPlay = new SkeuoButton { Icon = SkeuoIcon.Play,        Size = new Size(78, 78), CircularRing = true, LargeTransportIcon = true, IsActive = true };
            _btnNext = new SkeuoButton { Icon = SkeuoIcon.Next,        Size = new Size(54, 54), CircularRing = true, LargeTransportIcon = true };
            _btnFav  = new SkeuoButton { Icon = SkeuoIcon.StarOutline, Size = new Size(38, 38), CornerRadius = 8f };

            _volumeSlider = new SkeuoSlider
            {
                Size = new Size(108, 18),
                Maximum = 100,
                Value = 85,
                TrackThickness = 2,
                KnobRadius = 5
            };

            _bottomBar.Controls.AddRange(new Control[]
            {
                _lblTimeCur, _lblTrackIndex, _lblTimeTotal,
                _progress,
                _btnMode, _btnPrev, _btnPlay, _btnNext, _btnFav,
                _volumeSlider
            });

            Controls.Add(_stagePanel);
            Controls.Add(_drawerPanel);
            Controls.Add(_bottomBar);
            Controls.Add(_topBar);

            Resize += (s, e) => LayoutAll();
            _topBar.Resize += (s, e) => LayoutTop();
            _stagePanel.Resize += (s, e) =>
            {
                InvalidateCassetteCache();
                LayoutCassetteReels();
                _stagePanel.Invalidate();
            };
            _bottomBar.Resize += (s, e) => LayoutBottom();

            _reelTimer.Tick += ReelTimer_Tick;

            _list.ItemDoubleClick += () => { if (_list.SelectedIndex >= 0) _controller.PlayAt(_list.SelectedIndex); };

            LayoutAll();
        }

        private void ApplyLanguage()
        {
            Text = I18n.AppTitle();
            _lblDrawerTitle.Text = I18n.DrawerTitle();
            _btnLang.Caption = I18n.CycleLanguageLabel();
            _btnLang.Invalidate();

            _tip.SetToolTip(_btnOpenFolder,      I18n.OpenFolderTooltip());
            _tip.SetToolTip(_btnPickImage,       I18n.PickImageTooltip());
            _tip.SetToolTip(_btnAutoColor,       I18n.AutoColorTooltip());
            _tip.SetToolTip(_btnTheme,           I18n.ThemeTooltip());
            _tip.SetToolTip(_btnCassetteMode,    I18n.ThemeModeTooltip(_themeMode));
            _tip.SetToolTip(_btnVinylEffect,     I18n.VinylEffectTooltip(_effectCoordinator.IsVinylEnabled));
            _tip.SetToolTip(_btnLosslessRestore, I18n.LosslessRestoreTooltip(_effectCoordinator.IsLosslessRestoreEnabled));
            _tip.SetToolTip(_btnGlass,           I18n.GlassTooltip(_glassEnabled));
            _tip.SetToolTip(_btnLang,            I18n.LanguageTooltip());
            _tip.SetToolTip(_btnPlaylistDrawer,  I18n.PlaylistDrawerTooltip());
            _tip.SetToolTip(_btnMode,            I18n.ModeTooltip(_controller.Mode));
            _tip.SetToolTip(_btnFav,             I18n.FavTooltip());
            _tip.SetToolTip(_volumeSlider,     I18n.VolumeTooltip());

            _list.Invalidate();
            _stagePanel.Invalidate();
        }

        private void CycleLanguage()
        {
            I18n.Current = I18n.Current == AppLanguage.ZhCn ? AppLanguage.EnUs
                         : I18n.Current == AppLanguage.EnUs ? AppLanguage.JaJp
                         : AppLanguage.ZhCn;
            ApplyLanguage();
        }

        private void ReelTimer_Tick(object sender, EventArgs e)
        {
            if (!_reelStopwatch.IsRunning)
            {
                _reelStopwatch.Start();
                _lastReelTickMs = _reelStopwatch.ElapsedMilliseconds;
                return;
            }

            long nowMs = _reelStopwatch.ElapsedMilliseconds;
            float dt = Math.Max(0.001f, Math.Min(0.1f, (nowMs - _lastReelTickMs) / 1000f));
            _lastReelTickMs = nowMs;

            bool playing = _controller.IsPlaying;

            // —— 磁带轮惯性（仅磁带模式，与 CD/黑胶共用同一套阻尼逼近算法）——
            bool reelActive = _themeMode == PlayerThemeMode.Cassette && playing;
            float reelTarget = reelActive ? 210f : 0f;
            _reelVelocity = ApproachSpin(_reelVelocity, reelTarget, dt, 7.5f, 3.2f);

            if (_themeMode == PlayerThemeMode.Cassette)
            {
                if (!reelActive && Math.Abs(_reelVelocity) < 0.35f)
                {
                    _reelVelocity = 0f;
                    _reelTimer.Stop();
                    return;
                }

                float clampedProg = Math.Max(0f, Math.Min(1f, _progressRatio));
                float upperPackRatio = ComputeAreaConservedPackRatio(1f - clampedProg);
                float lowerPackRatio = ComputeAreaConservedPackRatio(clampedProg);

                float upperOmega = _reelVelocity / Math.Max(0.42f, upperPackRatio);
                float lowerOmega = _reelVelocity / Math.Max(0.42f, lowerPackRatio);

                _reelAngleDeg = (_reelAngleDeg + upperOmega * dt) % 360f;
                float lowerAngleDeg = (_reelAngleDeg * 0.65f + lowerOmega * dt * 0.35f) % 360f;

                _upperReel.AngleDeg = _reelAngleDeg;
                _lowerReel.AngleDeg = lowerAngleDeg;
                UpdateReelPackRatios();
                _upperReel.Invalidate();
                _lowerReel.Invalidate();
            }

            // —— CD / 黑胶光盘惯性（随身 CD 与点唱机模式，共用阻尼逼近）——
            bool discActive = (_themeMode == PlayerThemeMode.Cd || _themeMode == PlayerThemeMode.Vinyl) && playing;
            float discTarget = 0f;
            if (discActive)
                discTarget = _themeMode == PlayerThemeMode.Cd ? 45f : 160f;
            _discVelocity = ApproachSpin(_discVelocity, discTarget, dt, 6.0f, 2.8f);

            if (discActive || Math.Abs(_discVelocity) > 0.35f)
            {
                if (!discActive && Math.Abs(_discVelocity) < 0.35f)
                    _discVelocity = 0f;
                else
                    _discAngleDeg = (_discAngleDeg + _discVelocity * dt) % 360f;
            }

            // —— 唱臂 / 循迹位置阻尼趋近（0=外沿，1=内圈）——
            _armTarget = Math.Max(0f, Math.Min(1f, _progressRatio));
            float armBlend = Math.Min(1f, dt * 4.0f);
            _armPos += (_armTarget - _armPos) * armBlend;

            // 抬臂/落针：径向移动未就位时保持抬起，就位后阻尼落下
            bool armMoving = Math.Abs(_armPos - _armTarget) > 0.02f;
            float armLiftTarget = armMoving ? 1f : 0f;
            _armLift += (armLiftTarget - _armLift) * Math.Min(1f, dt * 3.0f);

            if (_themeMode != PlayerThemeMode.Cassette)
                _stagePanel.Invalidate();
        }

        private static float ComputeAreaConservedPackRatio(float remainingRatio)
        {
            float rem = Math.Max(0f, Math.Min(1f, remainingRatio));
            float hubSq = 0.42f * 0.42f;
            float maxSq = 1.0f;
            double rNorm = Math.Sqrt(hubSq + (maxSq - hubSq) * rem);
            return (float)Math.Max(0.45f, Math.Min(1.0f, rNorm));
        }

        private static float ApproachSpin(float velocity, float target, float dt, float accel, float decel)
        {
            float rate = Math.Abs(target) > Math.Abs(velocity) ? accel : decel;
            return velocity + (target - velocity) * Math.Min(1f, dt * rate);
        }

        private void LayoutCassetteReels()
        {
            if (_upperReel == null || _lowerReel == null) return;
            if (!_cassetteMode || _stagePanel.Width < 80 || _stagePanel.Height < 140)
            {
                _upperReel.Visible = false;
                _lowerReel.Visible = false;
                return;
            }

            var cassetteArea = new Rectangle(12, 8, Math.Max(80, _stagePanel.Width - 24), Math.Max(140, _stagePanel.Height - 16));
            var info = SkeuomorphicRenderer.ComputeCassetteLayout(cassetteArea);

            int boxSize = Math.Max(16, (int)Math.Round(info.MaxPackRadius * 2.08f));
            int half = boxSize / 2;

            _upperReel.Bounds = new Rectangle((int)Math.Round(info.UpperReelCenter.X) - half,
                                              (int)Math.Round(info.UpperReelCenter.Y) - half,
                                              boxSize, boxSize);
            _lowerReel.Bounds = new Rectangle((int)Math.Round(info.LowerReelCenter.X) - half,
                                              (int)Math.Round(info.LowerReelCenter.Y) - half,
                                              boxSize, boxSize);

            UpdateReelPackRatios();
            _upperReel.Visible = true;
            _lowerReel.Visible = true;
        }

        private void UpdateReelPackRatios()
        {
            float clamped = Math.Max(0f, Math.Min(1f, _progressRatio));
            _upperReel.PackRadiusRatio = ComputeAreaConservedPackRatio(1f - clamped);
            _lowerReel.PackRadiusRatio = ComputeAreaConservedPackRatio(clamped);
            _upperReel.HubRadiusRatio = 0.42f;
            _lowerReel.HubRadiusRatio = 0.42f;
        }

        private void LayoutAll()
        {
            if (_drawerOpen && WindowState == FormWindowState.Normal && Width < 720)
                Width = 720;

            LayoutTop();
            LayoutBottom();
            LayoutCassetteReels();
            _stagePanel?.Invalidate();
        }

        private void LayoutTop()
        {
            if (_topBar == null) return;
            var leftButtons = new[]
            {
                _btnOpenFolder, _btnPickImage, _btnAutoColor, _btnTheme, _btnCassetteMode,
                _btnVinylEffect, _btnLosslessRestore, _btnGlass, _btnLang
            };

            int padX = Math.Max(6, Math.Min(14, _topBar.Width / 36));
            int drawerW = _btnPlaylistDrawer != null ? Math.Max(26, _btnPlaylistDrawer.Width) : 34;
            int minGapToDrawer = Math.Max(4, padX / 2);
            int availForLeft = Math.Max(80, _topBar.Width - padX - drawerW - minGapToDrawer);

            int count = leftButtons.Length;
            int gap = 4;
            int btnSize = 34;
            int neededAtDefault = count * btnSize + Math.Max(0, count - 1) * gap;
            if (neededAtDefault > availForLeft && count > 0)
            {
                gap = availForLeft < 300 ? 2 : 3;
                btnSize = Math.Max(22, Math.Min(34, (availForLeft - Math.Max(0, count - 1) * gap) / count));
            }

            int y = Math.Max(2, (_topBar.Height - btnSize) / 2);
            int curX = padX;
            foreach (var btn in leftButtons)
            {
                if (btn == null) continue;
                btn.Size = new Size(btnSize, btnSize);
                btn.Location = new Point(curX, y);
                btn.Invalidate();
                curX += btnSize + gap;
            }

            if (_btnPlaylistDrawer != null)
            {
                int dy = Math.Max(2, (_topBar.Height - _btnPlaylistDrawer.Height) / 2);
                int dx = Math.Max(curX + minGapToDrawer, _topBar.Width - padX - _btnPlaylistDrawer.Width);
                _btnPlaylistDrawer.Location = new Point(dx, dy);
                _btnPlaylistDrawer.Invalidate();
            }
        }

        private void LayoutBottom()
        {
            if (_bottomBar == null) return;

            int padX = 24;
            int barW = Math.Max(140, _bottomBar.Width - padX * 2);

            _progress.Bounds = new Rectangle(padX, 8, barW, 18);

            int metaY = 30;
            _lblTimeCur.Location = new Point(padX, metaY);
            _lblTimeTotal.Location = new Point(padX + barW - _lblTimeTotal.Width, metaY);
            _lblTrackIndex.Location = new Point(padX + (barW - _lblTrackIndex.Width) / 2, metaY);

            int cx = _bottomBar.Width / 2;
            int playY = 64;
            _btnPlay.Location = new Point(cx - _btnPlay.Width / 2, playY);

            int prevX = _btnPlay.Left - 24 - _btnPrev.Width;
            int nextX = _btnPlay.Right + 24;
            int transportY = playY + (_btnPlay.Height - _btnPrev.Height) / 2;

            _btnPrev.Location = new Point(Math.Max(padX + 46, prevX), transportY);
            _btnNext.Location = new Point(Math.Min(_bottomBar.Width - padX - 46 - _btnNext.Width, nextX), transportY);

            int sideY = transportY + (_btnPrev.Height - _btnMode.Height) / 2;
            _btnMode.Location = new Point(padX, sideY);
            _btnFav.Location  = new Point(_bottomBar.Width - padX - _btnFav.Width, sideY);

            int volW = Math.Min(116, Math.Max(74, barW / 4));
            _volumeSlider.Size = new Size(volW, 18);
            _volumeSlider.Location = new Point(_bottomBar.Width - padX - _volumeSlider.Width, _bottomBar.Height - 28);
        }

        private void UpdateModeButtonVisual()
        {
            var m = _controller.Mode;
            _btnMode.Icon = m == PlayMode.RepeatOne ? SkeuoIcon.RepeatOne
                          : m == PlayMode.Shuffle   ? SkeuoIcon.Shuffle
                          : SkeuoIcon.RepeatAll;
            _btnMode.IsActive = m != PlayMode.RepeatAll;
            _btnMode.Invalidate();
            _tip.SetToolTip(_btnMode, I18n.ModeTooltip(m));
        }

        private void WireEvents()
        {
            _theme.ThemeChanged += (s, e) =>
            {
                InvalidateCassetteCache();
                ApplyTheme();
            };

            _btnOpenFolder.Click += (s, e) => OpenFolder();
            _btnPickImage.Click  += (s, e) => PickMonetImage();
            _btnAutoColor.Click  += (s, e) =>
            {
                _theme.AutoCoverAccent = !_theme.AutoCoverAccent;
                _btnAutoColor.IsActive = _theme.AutoCoverAccent;
                _btnAutoColor.Invalidate();
                if (_theme.AutoCoverAccent && _currentCover != null)
                    _theme.SetAccentFromImage(_currentCover);
            };
            _btnTheme.Click += (s, e) => _theme.ToggleDark();
            _btnCassetteMode.Click += (s, e) => ToggleCassetteMode();
            _btnVinylEffect.Click += (s, e) =>
            {
                var next = _effectCoordinator.ToggleVinyl();
                SyncEffectButtonsVisual();
                _tip.SetToolTip(_stagePanel, I18n.EffectChangedStatus(next));
            };
            _btnLosslessRestore.Click += (s, e) =>
            {
                var next = _effectCoordinator.ToggleLosslessRestore();
                SyncEffectButtonsVisual();
                _tip.SetToolTip(_stagePanel, I18n.EffectChangedStatus(next));
            };
            _btnGlass.Click += (s, e) => ToggleGlass();
            _effectCoordinator.ModeChanged += mode =>
            {
                if (InvokeRequired) { BeginInvoke(new Action(SyncEffectButtonsVisual)); return; }
                SyncEffectButtonsVisual();
            };
            _btnLang.Click += (s, e) => CycleLanguage();
            _btnPlaylistDrawer.Click += (s, e) => ToggleDrawer();

            _btnPrev.Click += (s, e) => _controller.Previous();
            _btnNext.Click += (s, e) => _controller.Next();
            _btnPlay.Click += (s, e) => _controller.TogglePlayPause();
            _btnMode.Click += (s, e) =>
            {
                _controller.CycleMode();
                UpdateModeButtonVisual();
            };
            _btnFav.Click += (s, e) => ToggleFavorite();

            _progress.ValueScrubbing += ms =>
            {
                _lblTimeCur.Text = FormatMs(ms);
                _progressRatio = _progress.Maximum > 0 ? Math.Max(0f, Math.Min(1f, ms / (float)_progress.Maximum)) : 0f;
                if (_cassetteMode)
                {
                    UpdateReelPackRatios();
                    _upperReel.Invalidate();
                    _lowerReel.Invalidate();
                }
            };
            _progress.ValueSubmitted += ms => _controller.SeekTo(ms);

            _volumeSlider.ValueScrubbing += v => _controller.Volume = v / 100f;
            _volumeSlider.ValueSubmitted += v => _controller.Volume = v / 100f;

            _controller.TrackChanged += track =>
            {
                if (InvokeRequired) { BeginInvoke(new Action(() => OnTrackChanged(track))); return; }
                OnTrackChanged(track);
            };
            _controller.PlayStateChanged += playing =>
            {
                if (InvokeRequired) { BeginInvoke(new Action(() => OnPlayStateChanged(playing))); return; }
                OnPlayStateChanged(playing);
            };
            _controller.ProgressChanged += (pos, len) =>
            {
                if (InvokeRequired) { BeginInvoke(new Action(() => OnProgress(pos, len))); return; }
                OnProgress(pos, len);
            };
            _controller.StatusMessage += msg =>
            {
                if (InvokeRequired) { BeginInvoke(new Action(() => { _tip.SetToolTip(_stagePanel, msg); })); return; }
                _tip.SetToolTip(_stagePanel, msg);
            };
        }

        private void ToggleCassetteMode()
        {
            // 四态循环：Default → Cassette → Cd → Vinyl → Default
            _themeMode = (PlayerThemeMode)(((int)_themeMode + 1) % 4);
            _cassetteMode = _themeMode == PlayerThemeMode.Cassette;
            _btnCassetteMode.IsActive = _cassetteMode;
            _btnCassetteMode.Invalidate();
            _tip.SetToolTip(_btnCassetteMode, ThemeModeTooltip());
            InvalidateCassetteCache();
            LayoutCassetteReels();
            SyncReelTimer();
            _stagePanel.Invalidate();
        }

        private string ThemeModeTooltip() => I18n.ThemeModeTooltip(_themeMode);

        private void SyncReelTimer()
        {
            bool hasStage = _themeMode != PlayerThemeMode.Default;
            bool spinning = Math.Abs(_reelVelocity) > 0.35f || Math.Abs(_discVelocity) > 0.35f;
            bool shouldRun = hasStage && (_controller.IsPlaying || spinning);
            if (shouldRun)
            {
                if (!_reelStopwatch.IsRunning)
                    _reelStopwatch.Start();
                _lastReelTickMs = _reelStopwatch.ElapsedMilliseconds;
                if (!_reelTimer.Enabled)
                    _reelTimer.Start();
            }
            else if (!spinning)
            {
                _reelTimer.Stop();
            }
        }

        private void SyncEffectButtonsVisual()
        {
            bool vinylOn = _effectCoordinator.IsVinylEnabled;
            bool restoreOn = _effectCoordinator.IsLosslessRestoreEnabled;

            _btnVinylEffect.IsActive = vinylOn;
            _btnLosslessRestore.IsActive = restoreOn;

            _btnVinylEffect.Invalidate();
            _btnLosslessRestore.Invalidate();

            _tip.SetToolTip(_btnVinylEffect, I18n.VinylEffectTooltip(vinylOn));
            _tip.SetToolTip(_btnLosslessRestore, I18n.LosslessRestoreTooltip(restoreOn));
        }

        private void ToggleDrawer()
        {
            _drawerOpen = !_drawerOpen;
            _btnPlaylistDrawer.IsActive = _drawerOpen;
            _btnPlaylistDrawer.Invalidate();

            if (_drawerOpen)
            {
                if (WindowState == FormWindowState.Normal && Width < 720)
                    Width = 720;
                _drawerPanel.Visible = true;
            }
            else
            {
                _drawerPanel.Visible = false;
                if (WindowState == FormWindowState.Normal)
                {
                    int targetW = Math.Max(MinimumSize.Width, Width - _drawerPanel.Width);
                    if (Width > 560 && targetW < Width)
                        Width = targetW;
                }
            }

            LayoutAll();
        }

        private void ToggleFavorite()
        {
            if (_activeTrack == null || string.IsNullOrEmpty(_activeTrack.FilePath)) return;
            if (!_favorites.Add(_activeTrack.FilePath))
                _favorites.Remove(_activeTrack.FilePath);
            SyncFavoriteButton();
        }

        private void SyncFavoriteButton()
        {
            bool fav = _activeTrack != null && !string.IsNullOrEmpty(_activeTrack.FilePath) && _favorites.Contains(_activeTrack.FilePath);
            _btnFav.IsActive = fav;
            _btnFav.Invalidate();
        }

        private void UpdateTrackIndexLabel()
        {
            int total = _playlist.Count;
            int cur = (_controller.CurrentIndex >= 0 && total > 0) ? (_controller.CurrentIndex + 1) : 0;
            _lblTrackIndex.Text = $"{cur}/{total}";
        }

        private async void OpenFolder()
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = I18n.FolderDialogDescription(),
                ShowNewFolderButton = false
            };
            if (!string.IsNullOrEmpty(_library.LastFolder))
                dlg.SelectedPath = _library.LastFolder;

            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            string folder = dlg.SelectedPath;
            string originalTitle = Text;
            Cursor = Cursors.WaitCursor;
            _tip.SetToolTip(_stagePanel, I18n.ScanningStatus());
            Text = I18n.ScanningWindowTitle(0);

            var scanProgress = new Progress<int>(count =>
            {
                Text = I18n.ScanningWindowTitle(count);
                _tip.SetToolTip(_stagePanel, I18n.ScanningProgressStatus(count));
            });

            List<TrackInfo> tracks = null;
            try
            {
                tracks = await Task.Run(() => _library.ScanFolder(folder, scanProgress));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, I18n.ScanFailedMsg(ex.Message), I18n.ScanFailedTitle(),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor = Cursors.Default;
                Text = originalTitle;
            }

            if (tracks == null) return;

            _controller.Stop();
            _effectCoordinator.SetCurrentTrackExtension(string.Empty);
            _activeTrack = null;
            _progressRatio = 0f;
            InvalidateCassetteCache();
            SetCover(null);

            foreach (var t in _playlist) t.DisposeCover();
            _playlist.Clear();
            _playlist.AddRange(tracks);

            _list.BeginUpdate();
            _list.ClearItems();
            foreach (var t in _playlist) _list.Add(t);
            _list.EndUpdate();

            if (_playlist.Count == 0)
            {
                _tip.SetToolTip(_stagePanel, I18n.NoSupportedFilesStatus());
                MessageBox.Show(this, I18n.NoSupportedFilesMsg(), I18n.InfoTitle(),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                _list.SelectedIndex = 0;
                _tip.SetToolTip(_stagePanel, I18n.LoadedTracksStatus(_playlist.Count));
            }

            UpdateTrackIndexLabel();
            SyncFavoriteButton();
            LayoutCassetteReels();
            _stagePanel.Invalidate();
            _list.Invalidate();
        }

        private void PickMonetImage()
        {
            using var dlg = new OpenFileDialog
            {
                Title = I18n.PickImageTitle(),
                Filter = I18n.ImageFilter()
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                using var img = Image.FromFile(dlg.FileName);
                _theme.AutoCoverAccent = false;
                _btnAutoColor.IsActive = false;
                _btnAutoColor.Invalidate();
                _theme.SetAccentFromImage(img);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, I18n.ImageLoadFailedMsg(ex.Message), I18n.ScanFailedTitle(),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnTrackChanged(TrackInfo track)
        {
            _activeTrack = track;
            _progressRatio = 0f;
            _armPos = 0f;
            _armTarget = 0f;
            _armLift = 1f;
            InvalidateCassetteCache();
            SetCover(track);
            UpdateTrackIndexLabel();
            SyncFavoriteButton();
            if (_cassetteMode)
            {
                UpdateReelPackRatios();
                _upperReel.Invalidate();
                _lowerReel.Invalidate();
            }
            _stagePanel.Invalidate();

            for (int i = 0; i < _list.Count; i++)
            {
                if (ReferenceEquals(_list[i], track))
                {
                    if (_list.SelectedIndex != i) _list.SelectedIndex = i;
                    _list.CurrentIndex = i;
                    _list.Invalidate();
                    break;
                }
            }
        }

        private void OnPlayStateChanged(bool playing)
        {
            _btnPlay.Icon = playing ? SkeuoIcon.Pause : SkeuoIcon.Play;
            _btnPlay.Invalidate();
            SyncReelTimer();
            if (!_cassetteMode)
                _stagePanel.Invalidate();
        }

        private void OnProgress(long pos, long len)
        {
            _lblTimeTotal.Text = len > 0 ? FormatMs(len) : "--:--";
            if (!_progress.IsDragging)
            {
                long effectiveMax = len > 0 ? len : Math.Max(1L, pos);
                _progress.Maximum = Math.Max(1L, effectiveMax);
                _progress.Value = Math.Max(0L, Math.Min(_progress.Maximum, pos));
                _progressRatio = (len > 0 && _progress.Maximum > 0)
                    ? Math.Max(0f, Math.Min(1f, pos / (float)_progress.Maximum))
                    : 0f;
                _progress.Invalidate();
                _lblTimeCur.Text = FormatMs(pos);

                if (_cassetteMode)
                {
                    UpdateReelPackRatios();
                    _upperReel.Invalidate();
                    _lowerReel.Invalidate();
                }
            }
        }

        private void SetCover(TrackInfo track)
        {
            Image oldCover = _currentCover;
            bool oldOwned = _ownsCurrentCover;
            _currentCover = null;
            _ownsCurrentCover = false;

            if (oldOwned && oldCover != null)
            {
                try { oldCover.Dispose(); } catch { }
            }

            if (track != null)
            {
                if (track.CoverImage == null && track.CoverBytes != null)
                {
                    track.CoverImage = MetadataReader.DecodeImage(track.CoverBytes);
                    track.CoverBytes = null;
                }
                _currentCover = track.CoverImage;
                _ownsCurrentCover = false;
            }

            if (_theme.AutoCoverAccent)
            {
                if (_currentCover != null) _theme.SetAccentFromImage(_currentCover);
                else _theme.ResetAccent();
            }

            _stagePanel.Invalidate();
        }

        private void ApplyTheme()
        {
            var p = _theme.Palette;
            bool glassBg = _glassEnabled;
            BackColor = p.WindowBg; // 窗体自身绘制由 OnPaintBackground 接管（玻璃开启时铺毛玻璃）
            SetGlassBackColor(_topBar, glassBg, p.WindowBg);
            SetGlassBackColor(_stagePanel, glassBg, p.WindowBg);
            SetGlassBackColor(_bottomBar, glassBg, p.WindowBg);
            SetGlassBackColor(_drawerPanel, glassBg, p.PanelBg);

            _upperReel.IsDarkTheme = p.IsDark;
            _lowerReel.IsDarkTheme = p.IsDark;

            // 自绘列表：绑定主题；背景由控件自绘，玻璃模式下退回面板实色，避免透明背景异常
            _list.Theme = _theme;
            SetGlassBackColor(_list, glassBg, p.PanelBg);
            _list.ForeColor = p.TextPrimary;
            _lblTimeCur.ForeColor = p.TextSecondary;
            _lblTrackIndex.ForeColor = p.TextMuted;
            _lblTimeTotal.ForeColor = p.TextSecondary;
            WireGlassTimeLabelPaint(_lblTimeCur);
            WireGlassTimeLabelPaint(_lblTrackIndex);
            WireGlassTimeLabelPaint(_lblTimeTotal);

            foreach (Control c in _drawerPanel.Controls)
            {
                if (c is Panel hp)
                {
                    SetGlassBackColor(hp, glassBg, p.PanelBg);
                    foreach (Control hc in hp.Controls)
                    {
                        hc.ForeColor = p.TextPrimary;
                        hc.BackColor = p.PanelBg;
                    }
                }
            }

            foreach (var b in new[]
            {
                _btnOpenFolder, _btnPickImage, _btnAutoColor, _btnTheme, _btnCassetteMode,
                _btnVinylEffect, _btnLosslessRestore, _btnGlass, _btnLang, _btnPlaylistDrawer,
                _btnMode, _btnPrev, _btnPlay, _btnNext, _btnFav
            })
            {
                if (b == null) continue;
                b.Theme = _theme;
                SetGlassBackColor(b, glassBg, p.WindowBg);
                b.Invalidate();
            }

            foreach (var s in new[] { _progress, _volumeSlider })
            {
                if (s == null) continue;
                s.Theme = _theme;
                SetGlassBackColor(s, glassBg, p.WindowBg);
                s.Invalidate();
            }

            _stagePanel.Invalidate();
            _list.Invalidate();
            Invalidate(true);
        }

        /// <summary>
        /// 玻璃开启时尝试把控件背景设为透明；控件不支持透明背景时退回实色，避免抛异常。
        /// </summary>
        private static void SetGlassBackColor(Control c, bool glassBg, Color normal)
        {
            if (c == null) return;
            if (!glassBg)
            {
                c.BackColor = normal;
                return;
            }
            try
            {
                c.BackColor = Color.Transparent;
            }
            catch (ArgumentException)
            {
                // 该控件不支持透明背景：退回主题实色（毛玻璃仍会透过窗体背景显示在其周围）
                c.BackColor = normal;
            }
        }

        private void ToggleGlass()
        {
            _glassEnabled = !_glassEnabled;
            _btnGlass.IsActive = _glassEnabled;
            if (_glassEnabled) _glass.Enable(); else _glass.Disable();
            InvalidateGlassSurfaces();
            ApplyTheme();
            _tip.SetToolTip(_btnGlass, I18n.GlassTooltip(_glassEnabled));
            if (_glassEnabled) _glass.RequestRefresh();
        }

        private void InvalidateGlassSurfaces()
        {
            if (_topBar != null) _topBar.Invalidate(false);
            if (_stagePanel != null) _stagePanel.Invalidate(false);
            if (_bottomBar != null) _bottomBar.Invalidate(false);
            if (_drawerPanel != null) _drawerPanel.Invalidate(false);
        }

        /// <summary>玻璃模式下用引擎绘制背景；返回 true 表示已绘制</summary>
        private bool DrawGlassBackground(Graphics g, Rectangle bounds)
        {
            if (!_glassEnabled || _glass == null) return false;
            var p = _theme.Palette;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            _glass.DrawBackground(g, bounds, ClientRectangle, p.WindowBg, p.IsDark ? 0.34f : 0.24f, p.IsDark);
            return true;
        }

        internal bool TryDrawGlassForControl(Control child, Graphics g, Rectangle localRect)
        {
            if (!_glassEnabled || _glass == null || child == null || g == null || localRect.Width <= 0 || localRect.Height <= 0)
                return false;
            var p = _theme.Palette;
            if (p == null) return false;

            Point ptInForm;
            try
            {
                Point screenPt = child.PointToScreen(localRect.Location);
                ptInForm = PointToClient(screenPt);
            }
            catch
            {
                return false;
            }

            var targetInForm = new Rectangle(ptInForm, localRect.Size);
            var state = g.Save();
            try
            {
                // localRect 是控件局部坐标（通常原点为 0），而 targetInForm 是窗体坐标；
                // 需把窗体原点 ptInForm 平移到控件局部原点，玻璃板才不会整体偏移、外溢到相邻控件。
                g.TranslateTransform(-ptInForm.X, -ptInForm.Y);
                _glass.DrawBackground(g, targetInForm, ClientRectangle, p.WindowBg, p.IsDark ? 0.34f : 0.24f, p.IsDark);
            }
            finally
            {
                g.Restore(state);
            }
            return true;
        }

        private void WireGlassTimeLabelPaint(Label lbl)
        {
            if (lbl == null || lbl.Tag is "glass_paint_wired") return;
            lbl.Tag = "glass_paint_wired";
            lbl.Paint += (s, e) =>
            {
                if (!_glassEnabled) return;
                if (TryDrawGlassForControl(lbl, e.Graphics, lbl.ClientRectangle))
                {
                    // 重绘文字必须沿用标签自身的水平对齐，否则原生左/右对齐文字与居中重绘文字错位叠字。
                    TextFormatFlags hAlign;
                    if ((lbl.TextAlign & ContentAlignment.MiddleRight) != 0)
                        hAlign = TextFormatFlags.Right;
                    else if ((lbl.TextAlign & ContentAlignment.MiddleCenter) != 0)
                        hAlign = TextFormatFlags.HorizontalCenter;
                    else
                        hAlign = TextFormatFlags.Left;

                    TextRenderer.DrawText(e.Graphics, lbl.Text, lbl.Font, lbl.ClientRectangle, lbl.ForeColor,
                        hAlign | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            };
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (DrawGlassBackground(e.Graphics, ClientRectangle)) return;
            base.OnPaintBackground(e);
        }

        private Bitmap EnsureCassetteCache(Rectangle cassetteArea, ThemePalette p)
        {
            int cw = Math.Max(80, cassetteArea.Width);
            int ch = Math.Max(140, cassetteArea.Height);
            TapeGrade grade = SkeuomorphicRenderer.ResolveTapeGrade(_activeTrack);
            string trackKey = _activeTrack != null
                ? (_activeTrack.FilePath + "|" + _activeTrack.DisplayTitle + "|" + _activeTrack.DisplayArtist)
                : "<default>";
            string key = $"{cw}x{ch}|{(_glassEnabled ? "G" : "0")}|{(p.IsDark ? "D" : "L")}|{(int)I18n.Current}|{(int)grade}|{trackKey}";

            if (_cassetteCache != null && _cassetteCacheKey == key && _cassetteCache.Width == cw && _cassetteCache.Height == ch)
                return _cassetteCache;

            _cassetteCache?.Dispose();
            _cassetteCache = new Bitmap(cw, ch, PixelFormat.Format32bppArgb);
            using (var cg = Graphics.FromImage(_cassetteCache))
            {
                cg.Clear(_glassEnabled ? Color.Transparent : p.WindowBg);
                SkeuomorphicRenderer.DrawSonyCassetteShell(cg, new Rectangle(0, 0, cw, ch), _activeTrack, p);
            }
            _cassetteCacheKey = key;
            return _cassetteCache;
        }

        private void StagePanel_Paint(object sender, PaintEventArgs e)
        {
            var p = _theme.Palette;
            Graphics g = e.Graphics;
            int w = _stagePanel.Width;
            int h = _stagePanel.Height;
            if (!TryDrawGlassForControl(_stagePanel, g, new Rectangle(0, 0, w, h)))
                g.Clear(p.WindowBg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            if (w <= 40 || h <= 60) return;

            var stageArea = new Rectangle(12, 8, Math.Max(80, w - 24), Math.Max(120, h - 16));
            var grade = SkeuomorphicRenderer.ResolveTapeGrade(_activeTrack);

            switch (_themeMode)
            {
                case PlayerThemeMode.Cassette:
                {
                    var cached = EnsureCassetteCache(stageArea, p);
                    g.DrawImage(cached, stageArea.X, stageArea.Y, stageArea.Width, stageArea.Height);
                    return;
                }
                case PlayerThemeMode.Cd:
                    SkeuomorphicRenderer.DrawCompactDiscStage(g, stageArea, _activeTrack, grade,
                        _discAngleDeg, _armPos, _controller.IsPlaying,
                        _controller.GetCurrentPositionMs(), _controller.TotalDurationMs, p);
                    return;
                case PlayerThemeMode.Vinyl:
                    SkeuomorphicRenderer.DrawJukeboxVinylStage(g, stageArea, _activeTrack, grade,
                        _discAngleDeg, _armPos, _armLift, _controller.IsPlaying, p);
                    return;
                default:
                    break;
            }

            int metaReserve = 122;
            int maxCoverByH = Math.Max(110, h - metaReserve - 20);
            int maxCoverByW = Math.Max(110, w - 72);
            int coverSize = Math.Min(286, Math.Min(maxCoverByW, maxCoverByH));

            int coverX = (w - coverSize) / 2;
            int coverY = Math.Max(8, (h - metaReserve - coverSize) / 2);
            var coverRect = new Rectangle(coverX, coverY, coverSize, coverSize);

            SkeuomorphicRenderer.DrawFrame(g, coverRect, p, _currentCover, _controller.IsPlaying);

            int infoTop = coverRect.Bottom + 12;
            int textW = Math.Max(80, w - 48);
            int textX = (w - textW) / 2;

            using var sfCenter = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };

            if (_activeTrack != null)
            {
                var badgeParts = new List<string>
                {
                    _activeTrack.Extension.TrimStart('.').ToUpperInvariant()
                };
                if (_activeTrack.SampleRate > 0)
                    badgeParts.Add($"{(_activeTrack.SampleRate / 1000.0):0.#}kHz");
                if (_activeTrack.SourceBitrateKbps > 0)
                    badgeParts.Add($"{_activeTrack.SourceBitrateKbps}kbps");
                string formatBadge = string.Join(" ", badgeParts);

                if (_activeTrack.IsHiRes)
                {
                    float badgeW = 54f;
                    float badgeH = 22f;
                    float bx = textX + (textW - badgeW) / 2f;
                    SkeuomorphicRenderer.DrawHiResBadge(g, new RectangleF(bx, infoTop - 2f, badgeW, badgeH));
                    infoTop += 26;
                }

                using var fBadge = new Font("Segoe UI", 8f, FontStyle.Regular);
                using var bBadge = new SolidBrush(p.TextMuted);
                g.DrawString(formatBadge, fBadge, bBadge, new RectangleF(textX, infoTop, textW, 16), sfCenter);

                int titleY = infoTop + 18;
                using var fTitle = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold);
                using var bTitle = new SolidBrush(p.TextPrimary);
                g.DrawString(_activeTrack.DisplayTitle, fTitle, bTitle, new RectangleF(textX, titleY, textW, 24), sfCenter);

                int artistY = titleY + 25;
                using var fArtist = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
                using var bArtist = new SolidBrush(p.TextSecondary);
                g.DrawString(_activeTrack.DisplayArtist, fArtist, bArtist, new RectangleF(textX, artistY, textW, 20), sfCenter);

                if (!string.IsNullOrWhiteSpace(_activeTrack.Album))
                {
                    int albumY = artistY + 20;
                    using var fAlbum = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
                    using var bAlbum = new SolidBrush(p.TextMuted);
                    g.DrawString(_activeTrack.Album, fAlbum, bAlbum, new RectangleF(textX, albumY, textW, 18), sfCenter);
                }
            }
            else
            {
                using var fTitle = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
                using var bTitle = new SolidBrush(p.TextPrimary);
                g.DrawString("WALKMAN", fTitle, bTitle, new RectangleF(textX, infoTop + 14, textW, 24), sfCenter);

                using var fSub = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);
                using var bSub = new SolidBrush(p.TextMuted);
                g.DrawString(I18n.EmptyStageHint(), fSub, bSub, new RectangleF(textX, infoTop + 40, textW, 20), sfCenter);
            }
        }

        private static string FormatMs(long ms)
        {
            if (ms < 0) ms = 0;
            long sec = ms / 1000;
            long m = sec / 60;
            long s = sec % 60;
            return $"{m:D2}:{s:D2}";
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Space:
                    _controller.TogglePlayPause();
                    return true;
                case Keys.Left:
                    if (!_list.Focused) { _controller.Previous(); return true; }
                    break;
                case Keys.Right:
                    if (!_list.Focused) { _controller.Next(); return true; }
                    break;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            _glass?.RequestRefresh();
            _reelTimer.Stop();
            _reelTimer.Dispose();
            _reelStopwatch.Stop();
            _cassetteCache?.Dispose();
            _cassetteCache = null;
            if (_formIcon != null)
            {
                try { _formIcon.Dispose(); } catch { }
                _formIcon = null;
            }
            _glass?.Dispose();
            _controller?.Dispose();
            _currentCover = null;
            foreach (var t in _playlist) t.DisposeCover();
            base.OnFormClosing(e);
        }
    }

    internal static class Program
    {
        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        private const uint COINIT_APARTMENTTHREADED = 0x2;

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
            MfRuntime.Start();

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    var ex = e.ExceptionObject as Exception;
                    MessageBox.Show(ex?.ToString() ?? "未知错误", "未处理异常",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            };

            try
            {
                Application.Run(new MainForm());
            }
            finally
            {
                MfRuntime.Shutdown();
                CoUninitialize();
            }
        }
    }
}