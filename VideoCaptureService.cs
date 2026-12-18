using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;

namespace H08Multispectral;

public sealed class VideoCaptureService
{
    private readonly object _recordLock = new();
    private CancellationTokenSource? _cancellation;
    private Task? _worker;
    private BitmapSource? _latestFrame;
    private long _frameSequence;
    private string? _error;
    private VideoWriter? _recorder;
    private string? _recordingPath;
    private DateTime _recordingStartedUtc;

    public BitmapSource? LatestFrame => Volatile.Read(ref _latestFrame);
    public long FrameSequence => Volatile.Read(ref _frameSequence);
    public string? Error => Volatile.Read(ref _error);
    public bool IsRunning => _worker is { IsCompleted: false };

    public bool IsRecording
    {
        get { lock (_recordLock) return _recorder is not null; }
    }

    public TimeSpan RecordingElapsed
    {
        get { lock (_recordLock) return _recorder is not null ? DateTime.UtcNow - _recordingStartedUtc : TimeSpan.Zero; }
    }

    public string StartRecording(string directory, string baseFileName)
    {
        if (_latestFrame is not { } frame)
        {
            throw new InvalidOperationException("Chưa có khung hình video để ghi.");
        }

        Directory.CreateDirectory(directory);
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;

        lock (_recordLock)
        {
            StopRecordingUnlocked();

            var mp4Path = Path.Combine(directory, baseFileName + ".mp4");
            var writer = new VideoWriter(mp4Path, VideoWriter.FourCC('m', 'p', '4', 'v'), 25, new Size(width, height), isColor: true);
            if (writer.IsOpened())
            {
                _recorder = writer;
                _recordingPath = mp4Path;
                _recordingStartedUtc = DateTime.UtcNow;
                return mp4Path;
            }

            writer.Dispose();
            var aviPath = Path.Combine(directory, baseFileName + ".avi");
            var aviWriter = new VideoWriter(aviPath, VideoWriter.FourCC('M', 'J', 'P', 'G'), 25, new Size(width, height), isColor: true);
            if (!aviWriter.IsOpened())
            {
                aviWriter.Dispose();
                throw new InvalidOperationException("Không khởi tạo được bộ mã hóa video trên máy này.");
            }

            _recorder = aviWriter;
            _recordingPath = aviPath;
            _recordingStartedUtc = DateTime.UtcNow;
            return aviPath;
        }
    }

    public string? StopRecording()
    {
        lock (_recordLock)
        {
            return StopRecordingUnlocked();
        }
    }

    private string? StopRecordingUnlocked()
    {
        var path = _recordingPath;
        if (_recorder is not null)
        {
            try { _recorder.Release(); } catch { }
            _recorder.Dispose();
            _recorder = null;
        }
        _recordingPath = null;
        return path;
    }

    public void Start(int deviceIndex)
    {
        if (IsRunning) throw new InvalidOperationException("Video capture is already running.");
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        Volatile.Write(ref _latestFrame, null);
        Interlocked.Exchange(ref _frameSequence, 0);
        Volatile.Write(ref _error, null);
        var token = _cancellation.Token;
        _worker = Task.Run(() => Capture(deviceIndex, token));
    }

    public async Task StopAsync()
    {
        StopRecording();
        _cancellation?.Cancel();
        if (_worker is not null) await _worker;
        _worker = null;
        _cancellation?.Dispose();
        _cancellation = null;
        Volatile.Write(ref _latestFrame, null);
        Interlocked.Exchange(ref _frameSequence, 0);
    }

    private void Capture(int deviceIndex, CancellationToken token)
    {
        try
        {
            for (var attempt = 0; attempt < 2 && !token.IsCancellationRequested; attempt++)
            {
                using var capture = new VideoCapture();
                if (!capture.Open(deviceIndex, VideoCaptureAPIs.DSHOW))
                    throw new InvalidOperationException("Không mở được thiết bị video. Đóng Windows Camera, OBS hoặc ứng dụng đang dùng camera rồi thử lại. Kiểm tra quyền Camera cho ứng dụng desktop trong Windows.");
                if (attempt == 0)
                {
                    capture.Set(VideoCaptureProperties.FourCC, VideoWriter.FourCC('M', 'J', 'P', 'G'));
                    capture.Set(VideoCaptureProperties.FrameWidth, 1280);
                    capture.Set(VideoCaptureProperties.FrameHeight, 720);
                    capture.Set(VideoCaptureProperties.Fps, 30);
                }

                using var frame = new Mat();
                using var bgr = new Mat();
                var lastFrame = Stopwatch.StartNew();
                var receivedFrame = false;
                while (!token.IsCancellationRequested)
                {
                    if (!capture.Read(frame) || frame.Empty())
                    {
                        if (lastFrame.Elapsed > TimeSpan.FromSeconds(6))
                        {
                            if (receivedFrame || attempt == 1)
                                throw new InvalidOperationException("Không nhận được khung hình. Kiểm tra nguồn camera, cáp HDMI–USB và đóng các ứng dụng camera khác, sau đó nhấn Mở video để thử lại.");
                            break;
                        }
                        token.WaitHandle.WaitOne(30);
                        continue;
                    }

                    if (token.IsCancellationRequested) return;
                    lastFrame.Restart();
                    receivedFrame = true;
                    var image = frame;
                    if (frame.Channels() == 4)
                    {
                        Cv2.CvtColor(frame, bgr, ColorConversionCodes.BGRA2BGR);
                        image = bgr;
                    }
                    else if (frame.Channels() == 1)
                    {
                        Cv2.CvtColor(frame, bgr, ColorConversionCodes.GRAY2BGR);
                        image = bgr;
                    }

                    lock (_recordLock)
                    {
                        if (_recorder is { } writer && writer.IsOpened())
                        {
                            writer.Write(image);
                        }
                    }

                    var stride = checked((int)image.Step());
                    var bitmap = BitmapSource.Create(image.Width, image.Height, 96, 96,
                        PixelFormats.Bgr24, null, image.Data, checked(stride * image.Height), stride);
                    bitmap.Freeze();
                    Volatile.Write(ref _latestFrame, bitmap);
                    Interlocked.Increment(ref _frameSequence);
                }
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                Volatile.Write(ref _error, ex is DllNotFoundException or TypeInitializationException
                    ? $"Không tải được thư viện video. Cần Windows x64 và Microsoft Visual C++ Redistributable 2015–2022 (x64). {ex.Message}"
                    : ex.Message);
        }
        finally
        {
            StopRecording();
            Volatile.Write(ref _latestFrame, null);
            Interlocked.Exchange(ref _frameSequence, 0);
        }
    }
}
