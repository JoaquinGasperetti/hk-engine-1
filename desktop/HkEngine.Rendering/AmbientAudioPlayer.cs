using System.IO;
using System.Windows.Media;

namespace HkEngine.Rendering;

public sealed class AmbientAudioPlayer : IDisposable
{
    private readonly MediaPlayer _player = new();
    private bool _disposed;

    public AmbientAudioPlayer()
    {
        _player.MediaEnded += (_, _) =>
        {
            if (_disposed) return;
            _player.Position = TimeSpan.Zero;
            _player.Play();
        };
    }

    public void PlayLoop(string? projectRoot, string? relativePath, double volume = 0.35)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(projectRoot) || string.IsNullOrWhiteSpace(relativePath)) return;
        var fullPath = Path.GetFullPath(Path.Combine(projectRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(fullPath)) return;
        try
        {
            _player.Open(new Uri(fullPath));
            _player.Volume = Math.Clamp(volume, 0, 1);
            _player.Play();
        }
        catch { /* ignore unsupported audio codecs gracefully */ }
    }

    public void Stop()
    {
        try
        {
            _player.Stop();
            _player.Close();
        }
        catch { /* ignore */ }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
