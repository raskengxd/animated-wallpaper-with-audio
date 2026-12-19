using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using NAudio.Vorbis;
using NAudio.Wave;

namespace LiveCenterWallpaper.Services;

public sealed class AudioService : IDisposable
{
    private readonly DispatcherTimer _fadeTimer;
    private WaveOutEvent? _outputDevice;
    private WaveStream? _reader;
    private LoopStream? _loopStream;
    private string _currentPath = string.Empty;

    private float _currentVolume;
    private float _targetVolume;
    private float _fadeStepPerTick;
    private bool _isPlaying;
    private bool _disposed;

    private const int FadeTickMs = 16;

    public bool IsLoaded => _outputDevice != null && _reader != null;
    public string CurrentPath => _currentPath;

    public AudioService()
    {
        _fadeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(FadeTickMs)
        };
        _fadeTimer.Tick += OnFadeTick;
    }

    public bool Load(string filePath)
    {
        StopAndDisposePlayer();

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            _currentPath = string.Empty;
            return false;
        }

        try
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            WaveStream reader = ext switch
            {
                ".ogg" => new VorbisWaveReader(filePath),
                ".m4a" or ".aac" or ".wma" or ".mp4" => new MediaFoundationReader(filePath),
                _ => CreateAudioReaderWithFallback(filePath)
            };

            var loop = new LoopStream(reader);
            var output = new WaveOutEvent
            {
                DesiredLatency = 120,
                Volume = 0f
            };
            output.Init(loop);

            _reader = reader;
            _loopStream = loop;
            _outputDevice = output;
            _currentPath = filePath;
            _currentVolume = 0f;
            _targetVolume = 0f;
            _isPlaying = false;

            output.Play();
            _isPlaying = true;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"AudioService.Load failed for '{filePath}': {ex.Message}");
            StopAndDisposePlayer();
            _currentPath = string.Empty;
            return false;
        }
    }

    private static WaveStream CreateAudioReaderWithFallback(string filePath)
    {
        try
        {
            return new AudioFileReader(filePath);
        }
        catch
        {
            return new MediaFoundationReader(filePath);
        }
    }

    public void SetTargetVolume(double volume, int fadeDurationMs)
    {
        if (_outputDevice == null) return;

        float clamped = (float)Math.Clamp(volume, 0.0, 1.0);
        _targetVolume = clamped;

        if (clamped > 0f && !_isPlaying)
        {
            try
            {
                _outputDevice.Play();
                _isPlaying = true;
            }
            catch
            {
                // Device may be temporarily unavailable
            }
        }

        if (fadeDurationMs <= FadeTickMs)
        {
            _fadeTimer.Stop();
            _currentVolume = clamped;
            ApplyVolume(_currentVolume);
            return;
        }

        float distance = Math.Abs(_targetVolume - _currentVolume);
        if (distance < 0.001f)
        {
            _fadeTimer.Stop();
            return;
        }

        float ticks = Math.Max(1f, fadeDurationMs / (float)FadeTickMs);
        _fadeStepPerTick = distance / ticks;

        if (!_fadeTimer.IsEnabled)
        {
            _fadeTimer.Start();
        }
    }

    public void Pause()
    {
        _fadeTimer.Stop();
        _currentVolume = 0f;
        _targetVolume = 0f;
        ApplyVolume(0f);

        if (_outputDevice != null && _isPlaying)
        {
            try
            {
                _outputDevice.Pause();
                _isPlaying = false;
            }
            catch
            {
                // Ignore
            }
        }
    }

    public void Resume()
    {
        if (_outputDevice != null && !_isPlaying)
        {
            try
            {
                _outputDevice.Play();
                _isPlaying = true;
            }
            catch
            {
                // Ignore
            }
        }
    }

    private void OnFadeTick(object? sender, EventArgs e)
    {
        if (_outputDevice == null)
        {
            _fadeTimer.Stop();
            return;
        }

        if (_currentVolume < _targetVolume)
        {
            _currentVolume = Math.Min(_targetVolume, _currentVolume + _fadeStepPerTick);
        }
        else if (_currentVolume > _targetVolume)
        {
            _currentVolume = Math.Max(_targetVolume, _currentVolume - _fadeStepPerTick);
        }

        ApplyVolume(_currentVolume);

        if (Math.Abs(_currentVolume - _targetVolume) < 0.001f)
        {
            _currentVolume = _targetVolume;
            ApplyVolume(_currentVolume);
            _fadeTimer.Stop();
        }
    }

    private void ApplyVolume(float volume)
    {
        try
        {
            if (_outputDevice != null)
            {
                _outputDevice.Volume = Math.Clamp(volume, 0f, 1f);
            }
        }
        catch
        {
            // Ignore transient device errors
        }
    }

    public void StopAndDisposePlayer()
    {
        _fadeTimer.Stop();
        _isPlaying = false;
        _currentVolume = 0f;
        _targetVolume = 0f;

        if (_outputDevice != null)
        {
            try { _outputDevice.Stop(); } catch { }
            try { _outputDevice.Dispose(); } catch { }
            _outputDevice = null;
        }

        if (_loopStream != null)
        {
            try { _loopStream.Dispose(); } catch { }
            _loopStream = null;
        }

        if (_reader != null)
        {
            try { _reader.Dispose(); } catch { }
            _reader = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAndDisposePlayer();
    }

    private sealed class LoopStream : WaveStream
    {
        private readonly WaveStream _sourceStream;

        public LoopStream(WaveStream sourceStream)
        {
            _sourceStream = sourceStream;
        }

        public override WaveFormat WaveFormat => _sourceStream.WaveFormat;

        public override long Length => _sourceStream.Length;

        public override long Position
        {
            get => _sourceStream.Position;
            set => _sourceStream.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int totalBytesRead = 0;

            while (totalBytesRead < count)
            {
                int bytesRead = _sourceStream.Read(buffer, offset + totalBytesRead, count - totalBytesRead);
                if (bytesRead == 0)
                {
                    if (_sourceStream.Position == 0)
                    {
                        break;
                    }
                    _sourceStream.Position = 0;
                }
                totalBytesRead += bytesRead;
            }

            return totalBytesRead;
        }
    }
}
