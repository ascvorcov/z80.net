using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using z80emu;
using z80view.Sound;

namespace z80view
{
    public class EmulatorViewModel : Avalonia.Diagnostics.ViewModels.ViewModelBase
    {
        private readonly IUIInvalidator invalidate;

        private readonly IAskUserFile askFile;

        private readonly ISoundDeviceSet soundDevice;

        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();

        private readonly AutoResetEvent nextFrame = new AutoResetEvent(false);

        private readonly Thread drawingThread;

        private readonly Thread emulatorThread;

        private readonly Thread soundThread;

        private readonly Emulator emulator;

        private readonly ExecutionTraceRecorder traceRecorder;

        private readonly string traceOutputPath;

        private readonly KeyMapping keyMapping;

        private readonly BlockingCollection<SoundEventArgs> sound = new BlockingCollection<SoundEventArgs>();

        private volatile FrameEventArgs frame;

        public EmulatorViewModel(
            IUIInvalidator invalidate, 
            IAskUserFile askFile, 
            ISoundDeviceSet sound, 
            Emulator emulator,
            string startupSnapshot = null,
            string traceOutputPath = null)
        {
            this.invalidate = invalidate;
            this.askFile = askFile;
            this.soundDevice = sound;
            this.emulator = emulator;
            this.traceRecorder = new ExecutionTraceRecorder(emulator);
            this.traceOutputPath = traceOutputPath;

            this.keyMapping = new KeyMapping();
            this.Bitmap = new WriteableBitmap(new Avalonia.PixelSize(352, 312), new Avalonia.Vector(1, 1), PixelFormat.Rgba8888);
            this.DumpCommand = new ActionCommand(Dump);
            this.LoadCommand = new ActionCommand(Load);
            this.TraceCommand = new ActionCommand(SaveTrace);

            if (!string.IsNullOrWhiteSpace(startupSnapshot))
            {
                this.emulator.Load(startupSnapshot);
                this.soundDevice.Reset();
            }

            this.emulatorThread = new Thread(RunEmulator);
            this.emulatorThread.Start();

            this.drawingThread = new Thread(DrawScreen);
            this.drawingThread.Start();

            this.soundThread = new Thread(PlaySound);
            this.soundThread.Start();
        }

        public ICommand DumpCommand { get; }

        public ICommand LoadCommand { get; }

        public ICommand TraceCommand { get; }

        public WriteableBitmap Bitmap { get; }

        public string FPS {get;set;}

        public string LostSoundFrames {get;set;}

        public int Delay {get;set;} = 10;
        
        public void Stop()
        {
            if (this.cancellation.IsCancellationRequested)
            {
                return;
            }

            this.cancellation.Cancel();
            this.sound.CompleteAdding();

            this.emulatorThread.Join();
            this.drawingThread.Join();
            this.soundThread.Join();
            SaveTraceOutput();
            this.traceRecorder.Dispose();

            this.cancellation.Dispose();
            this.nextFrame.Dispose();
            this.sound.Dispose();
            this.soundDevice.Dispose();
        }

        public void KeyDown(Avalonia.Input.KeyEventArgs args)
        {
            var keys = this.keyMapping.Map(args);
            if (keys.Length > 0)
            {
                foreach (var k in keys)
                {
                    this.emulator.KeyDown(k);
                }
            }
        }

        public void KeyUp(Avalonia.Input.KeyEventArgs args)
        {
            var keys = this.keyMapping.Map(args);
            if (keys.Length > 0)
            {
                foreach (var k in keys)
                {
                    this.emulator.KeyUp(k);
                }
            }
        }

        private void Dump()
        {
            this.emulator.Dump();
        }

        private async void Load()
        {
            var file = await this.askFile.AskFile();
            if (file != null)
            {
                if (Path.GetExtension(file).Equals(".tap", StringComparison.OrdinalIgnoreCase))
                {
                    this.traceRecorder.Stop();
                }

                this.emulator.Load(file);
                this.soundDevice.Reset();
            }
        }

        private async void SaveTrace()
        {
            if (!this.traceRecorder.IsRecording)
            {
                return;
            }

            var file = await this.askFile.SaveTraceFile();
            if (file != null)
            {
                this.traceRecorder.Stop();
                this.traceRecorder.Save(file);
            }
        }

        private void SaveTraceOutput()
        {
            if (string.IsNullOrWhiteSpace(this.traceOutputPath))
                return;

            var snapshot = this.traceRecorder.GetSnapshot();
            if (string.IsNullOrWhiteSpace(snapshot.SnapshotSha256))
                return;

            try
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(this.traceOutputPath));
                if (!string.IsNullOrWhiteSpace(directory))
                    Directory.CreateDirectory(directory);
                this.traceRecorder.Stop();
                this.traceRecorder.Save(this.traceOutputPath);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Could not save execution trace: {error.Message}");
            }
        }

        private void RunEmulator()
        {
            this.emulator.NextFrame += args =>
            {
                Interlocked.Exchange(ref this.frame, args);
                this.nextFrame.Set();
            };

            this.emulator.NextSound += args =>
            {
                this.sound.Add(args);
            };

            this.emulator.Run(() => this.Delay, this.cancellation.Token);
        }

        private void PlaySound()
        {
            try
            {
                long frame = 0;
                int playedCount = 0;
                foreach (var snd in this.sound.GetConsumingEnumerable(this.cancellation.Token))
                {
                    frame++;
                        
                    if (this.soundDevice.Play(snd.GetFrame(), snd.Channel))
                        playedCount++;

                    if (frame % 100 == 0)
                    {
                        this.LostSoundFrames = "SND:" + (100 - playedCount).ToString("000");
                        this.RaisePropertyChanged(nameof(LostSoundFrames));
                        playedCount = 0;
                    }
                }
            }
            catch(OperationCanceledException)
            {}
        }

        private unsafe void DrawScreen()
        {
            try
            {
                var previousFrameTimestamp = DateTime.Now;
                while (!this.cancellation.IsCancellationRequested)
                {
                    nextFrame.WaitOne(1000);
                    if (frame == null)
                    {
                        continue;
                    }
                    
                    var n = this.frame.FrameNumber;
                    if (n % 100 == 0)
                    {
                        // every 100 frames, measure how long did it take to draw it
                        var newTimestamp = DateTime.Now;
                        var timeSpent = newTimestamp - previousFrameTimestamp;
                        previousFrameTimestamp = newTimestamp;

                        // 100 frames / {timeSpent}
                        var fps = (int)(100 / timeSpent.TotalSeconds);
                        this.FPS = "FPS:" + fps.ToString("0000");
                        this.RaisePropertyChanged(nameof(FPS));
                    }

                    var bmp = Bitmap;
                    using (var buf = bmp.Lock())
                    {
                        var pal = frame.Palette;
                        var src = frame.Frame;
                        var dst = (uint*) buf.Address;
                        switch (buf.Format)
                        {
                            case PixelFormat.Rgba8888:
                                for (int i = 0; i < src.Length; ++i)
                                {
                                    var c = pal[src[i]];
                                    var rgba = (uint)(c.B << 16 | c.G << 8 | c.R) | 0xFF000000;
                                    dst[i] = rgba;
                                }
                                break;
                            case PixelFormat.Bgra8888:
                                for (int i = 0; i < src.Length; ++i)
                                {
                                    var c = pal[src[i]];
                                    var rgba = (uint)(c.R << 16 | c.G << 8 | c.B) | 0xFF000000;
                                    dst[i] = rgba;
                                }
                                break;
                            default:
                                throw new NotImplementedException(buf.Format.ToString());
                        }
                    }

                    this.invalidate.Invalidate().Wait(this.cancellation.Token);
                }
            }
            catch(OperationCanceledException)
            {}
        }   
    }
}
