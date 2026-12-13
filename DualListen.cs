using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace DualListen
{
    static class Program
    {
        static Mutex singleInstance;

        [STAThread]
        static void Main(string[] args)
        {
            if (args != null && args.Length > 0 && args[0] == "--check")
            {
                Environment.Exit(Checker.Run());
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool created;
            singleInstance = new Mutex(true, @"Local\DualListen.SingleInstance", out created);
            if (!created)
            {
                MessageBox.Show("Dual Listen is already open.", "Dual Listen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Dual Listen could not start", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    enum DevKind
    {
        Wired,
        Bluetooth,
        HandsFree,
        Other
    }

    sealed class DeviceChoice
    {
        public string Id;
        public string Name;
        public DevKind Kind;
        public string Label;

        public override string ToString()
        {
            return Label;
        }
    }

    static class Devices
    {
        public static List<DeviceChoice> List(out string defaultId)
        {
            return List(DeviceState.Active, out defaultId);
        }

        public static List<DeviceChoice> List(DeviceState state, out string defaultId)
        {
            List<DeviceChoice> items = null;
            string def = null;
            Exception error = null;
            Thread thread = new Thread(delegate()
            {
                try
                {
                    items = ListCore(state, out def);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
            if (!thread.Join(8000))
            {
                defaultId = null;
                return new List<DeviceChoice>();
            }
            if (error != null) throw error;
            defaultId = def;
            if (items == null) items = new List<DeviceChoice>();
            return items;
        }

        static List<DeviceChoice> ListCore(DeviceState state, out string defaultId)
        {
            defaultId = null;
            var items = new List<DeviceChoice>();
            MMDeviceEnumerator enumerator = new MMDeviceEnumerator();
            try
            {
                if (enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                {
                    defaultId = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
                }
                MMDeviceCollection all = enumerator.EnumerateAudioEndPoints(DataFlow.Render, state);
                for (int i = 0; i < all.Count; i++)
                {
                    MMDevice device = all[i];
                    DeviceChoice choice = new DeviceChoice();
                    string name = null;
                    try { name = device.FriendlyName; } catch { }
                    if (name == null || name.Trim().Length == 0) continue;
                    choice.Id = device.ID;
                    choice.Name = name;
                    choice.Kind = Classify(device);
                    choice.Label = name + "  —  " + KindText(choice.Kind);
                    items.Add(choice);
                }
            }
            finally
            {
                enumerator.Dispose();
            }

            items.Sort(delegate(DeviceChoice a, DeviceChoice b)
            {
                int order = KindOrder(a.Kind).CompareTo(KindOrder(b.Kind));
                if (order != 0) return order;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return items;
        }

        public static DeviceChoice Find(List<DeviceChoice> items, string id)
        {
            if (id == null) return null;
            for (int i = 0; i < items.Count; i++)
            {
                if (SameId(items[i].Id, id)) return items[i];
            }
            return null;
        }

        public static bool SameId(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        public static DeviceChoice PreferredMain(List<DeviceChoice> items, string defaultId)
        {
            DeviceChoice headphones = First(items, DevKind.Wired, "Headphone", null);
            if (headphones != null) return headphones;
            DeviceChoice found = Find(items, defaultId);
            if (found != null && found.Kind != DevKind.HandsFree) return found;
            DeviceChoice speakers = First(items, DevKind.Wired, "Speaker", null);
            if (speakers != null) return speakers;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Kind != DevKind.HandsFree) return items[i];
            }
            if (items.Count > 0) return items[0];
            return null;
        }

        public static DeviceChoice PickCounterpart(DeviceChoice main, List<DeviceChoice> items)
        {
            List<string> copies = PickCopies(main, items);
            if (copies.Count == 0) return null;
            return Find(items, copies[0]);
        }

        public static List<string> PickCopies(DeviceChoice main, List<DeviceChoice> items)
        {
            List<string> ids = new List<string>();
            if (main == null) return ids;
            DeviceChoice headphones = First(items, DevKind.Wired, "Headphone", main.Id);
            DeviceChoice buds = First(items, DevKind.Bluetooth, "realme", main.Id);
            if (buds == null) buds = First(items, DevKind.Bluetooth, "Bud", main.Id);
            if (buds == null) buds = First(items, DevKind.Bluetooth, "Headphone", main.Id);
            if (buds == null) buds = First(items, DevKind.Bluetooth, null, main.Id);
            if (headphones != null) ids.Add(headphones.Id);
            if (buds != null) ids.Add(buds.Id);
            for (int i = 0; i < items.Count; i++)
            {
                DeviceChoice item = items[i];
                if (SameId(item.Id, main.Id)) continue;
                if (item.Kind == DevKind.HandsFree) continue;
                bool already = false;
                for (int c = 0; c < ids.Count; c++)
                {
                    if (SameId(ids[c], item.Id)) already = true;
                }
                if (!already) ids.Add(item.Id);
            }
            return ids;
        }

        static DeviceChoice First(List<DeviceChoice> items, DevKind kind, string namePart, string skipId)
        {
            DeviceChoice any = null;
            for (int i = 0; i < items.Count; i++)
            {
                DeviceChoice item = items[i];
                if (item.Kind != kind) continue;
                if (SameId(item.Id, skipId)) continue;
                if (any == null) any = item;
                if (namePart != null && item.Name.IndexOf(namePart, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return item;
                }
            }
            if (namePart == null) return any;
            return null;
        }

        static int KindOrder(DevKind kind)
        {
            if (kind == DevKind.Wired) return 0;
            if (kind == DevKind.Bluetooth) return 1;
            if (kind == DevKind.Other) return 2;
            return 3;
        }

        public static string KindText(DevKind kind)
        {
            if (kind == DevKind.Wired) return "wired";
            if (kind == DevKind.Bluetooth) return "bluetooth";
            if (kind == DevKind.HandsFree) return "bluetooth call mode";
            return "other";
        }

        static DevKind Classify(MMDevice device)
        {
            string blob = "";
            try { blob = device.FriendlyName ?? ""; } catch { }
            blob = blob.ToUpperInvariant();
            if (blob.IndexOf("HANDS-FREE") >= 0 || blob.IndexOf("BTHHFENUM") >= 0) return DevKind.HandsFree;
            if (blob.IndexOf("BTHENUM") >= 0 || blob.IndexOf("BTH") >= 0) return DevKind.Bluetooth;
            if (blob.IndexOf("REALTEK") >= 0 || blob.IndexOf("HDAUDIO") >= 0 || blob.IndexOf("INTELAUDIO") >= 0) return DevKind.Wired;
            return DevKind.Other;
        }
    }

    static class AudioPolicy
    {
        public static bool TrySetDefault(string deviceId, out string error)
        {
            error = null;
            try
            {
                PolicyConfigClient client = new PolicyConfigClient();
                int hr = SetAll(client, deviceId);
                if (hr == unchecked((int)0x80004002))
                {
                    error = FallbackMessage(hr);
                    return false;
                }
                if (hr != 0)
                {
                    error = FallbackMessage(hr);
                    return false;
                }
                MMDeviceEnumerator check = new MMDeviceEnumerator();
                try
                {
                    if (!check.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                        || !Devices.SameId(check.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID, deviceId))
                    {
                        error = "Windows did not switch the main device. Press Sound settings and choose it there. That page does not need an administrator.";
                        return false;
                    }
                }
                finally
                {
                    check.Dispose();
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "Windows did not change the main device. Press Sound settings and choose it there. That page does not need an administrator. " + ex.Message;
                return false;
            }
        }

        static int SetAll(object client, string deviceId)
        {
            int first = 0;
            bool any = false;
            for (int role = 0; role < 3; role++)
            {
                bool found;
                int hr = SetOne(client, deviceId, role, out found);
                if (!found) return unchecked((int)0x80004002);
                any = true;
                if (hr != 0 && first == 0) first = hr;
            }
            if (!any) return unchecked((int)0x80004002);
            return first;
        }

        static int SetOne(object client, string deviceId, int role, out bool found)
        {
            IPolicyConfig policy = client as IPolicyConfig;
            if (policy != null)
            {
                found = true;
                return policy.SetDefaultEndpoint(deviceId, role);
            }
            IPolicyConfig10 policy10 = client as IPolicyConfig10;
            if (policy10 != null)
            {
                found = true;
                return policy10.SetDefaultEndpoint(deviceId, role);
            }
            found = false;
            return unchecked((int)0x80004002);
        }

        public static string FallbackMessage(int hr)
        {
            return "Windows did not change the main device (" + hr.ToString("X8") + "). Press Sound settings and choose it there. That page does not need an administrator.";
        }
    }

    [ComImport]
    [Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    class PolicyConfigClient
    {
    }

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig]
        int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
        [PreserveSig]
        int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr ppFormat);
        [PreserveSig]
        int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig]
        int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig]
        int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig]
        int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig]
        int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
        [PreserveSig]
        int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig]
        int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);
        [PreserveSig]
        int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);
        [PreserveSig]
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
        [PreserveSig]
        int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int visible);
    }

    [ComImport]
    [Guid("CA286FC3-91FD-42C3-8E9B-CAAFA66242E3")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig10
    {
        [PreserveSig]
        int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
        [PreserveSig]
        int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr ppFormat);
        [PreserveSig]
        int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig]
        int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig]
        int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig]
        int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig]
        int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
        [PreserveSig]
        int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig]
        int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);
        [PreserveSig]
        int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);
        [PreserveSig]
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
        [PreserveSig]
        int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int visible);
    }

    sealed class VolumeProvider : IWaveProvider
    {
        readonly IWaveProvider source;
        readonly bool ieeeFloat;
        float volume;

        public VolumeProvider(IWaveProvider source, float volume)
        {
            this.source = source;
            this.volume = volume < 0f ? 0f : volume;
            ieeeFloat = source.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat;
        }

        public WaveFormat WaveFormat
        {
            get { return source.WaveFormat; }
        }

        public float Volume
        {
            get { return volume; }
            set { volume = value < 0f ? 0f : value; }
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            int read = source.Read(buffer, offset, count);
            if (read <= 0 || volume == 1f) return read;
            if (ieeeFloat)
            {
                int samples = read / 4;
                FloatBits bits = new FloatBits();
                for (int i = 0; i < samples; i++)
                {
                    int at = offset + i * 4;
                    bits.I = buffer[at] | (buffer[at + 1] << 8) | (buffer[at + 2] << 16) | (buffer[at + 3] << 24);
                    bits.F = bits.F * volume;
                    int raw = bits.I;
                    buffer[at] = (byte)raw;
                    buffer[at + 1] = (byte)(raw >> 8);
                    buffer[at + 2] = (byte)(raw >> 16);
                    buffer[at + 3] = (byte)(raw >> 24);
                }
            }
            return read;
        }
    }

    sealed class PlayerHandle : IDisposable
    {
        public WasapiOut Output;
        public MediaFoundationResampler Resampler;
        public VolumeProvider Volume;

        public void Dispose()
        {
            if (Output != null)
            {
                try { Output.Stop(); } catch { }
                try { Output.Dispose(); } catch { }
                Output = null;
            }
            if (Resampler != null)
            {
                try { Resampler.Dispose(); } catch { }
                Resampler = null;
            }
        }
    }

    static class AudioOutput
    {
        public static PlayerHandle Open(MMDevice device, IWaveProvider source, float volume, int latencyMs)
        {
            Exception last = null;
            int[] latencies = new int[] { latencyMs, 200, 300 };
            for (int i = 0; i < latencies.Length; i++)
            {
                PlayerHandle handle = null;
                try
                {
                    handle = TryOpen(device, source, volume, latencies[i]);
                    return handle;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (handle != null) handle.Dispose();
                }
            }
            throw new InvalidOperationException(Describe(device, last));
        }

        static PlayerHandle TryOpen(MMDevice device, IWaveProvider source, float volume, int latencyMs)
        {
            PlayerHandle handle = new PlayerHandle();
            Prepare(device);
            VolumeProvider gain = new VolumeProvider(source, volume < 0f ? 0f : volume);
            handle.Volume = gain;
            WasapiOut output = new WasapiOut(device, AudioClientShareMode.Shared, false, latencyMs);
            handle.Output = output;
            try
            {
                output.Init(gain);
            }
            catch
            {
                WaveFormat mix = device.AudioClient.MixFormat;
                MediaFoundationResampler resampler = new MediaFoundationResampler(gain, mix);
                resampler.ResamplerQuality = 60;
                handle.Resampler = resampler;
                output.Init(resampler);
            }
            try { output.Volume = 1f; } catch { }
            output.Play();
            return handle;
        }

        public static void Prepare(MMDevice device)
        {
            if (device == null) return;
            try
            {
                AudioEndpointVolume volume = device.AudioEndpointVolume;
                volume.Mute = false;
                if (device.FriendlyName.IndexOf("Speaker", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    volume.MasterVolumeLevelScalar = 1f;
                }
            }
            catch
            {
            }
        }

        static bool SameFormat(WaveFormat a, WaveFormat b)
        {
            return a.Encoding == b.Encoding
                && a.SampleRate == b.SampleRate
                && a.Channels == b.Channels
                && a.BitsPerSample == b.BitsPerSample
                && a.BlockAlign == b.BlockAlign;
        }

        public static string Describe(MMDevice device, Exception ex)
        {
            string name = device == null ? "That device" : device.FriendlyName;
            COMException com = ex as COMException;
            if (com == null && ex != null && ex.InnerException != null) com = ex.InnerException as COMException;
            if (com != null)
            {
                int hr = com.ErrorCode;
                if (hr == unchecked((int)0x8889000A))
                {
                    return name + " is busy. Wake the headphones and press Start sharing again.";
                }
                if (hr == unchecked((int)0x88890004) || hr == unchecked((int)0x80070490))
                {
                    return name + " disconnected. Reconnect it and press Refresh.";
                }
                return "Could not open " + name + ". " + com.Message;
            }
            if (ex == null) return "Could not open " + name + ".";
            return "Could not open " + name + ". " + ex.Message;
        }
    }

    sealed class MirrorSession : IDisposable
    {
        public readonly List<string> Warnings = new List<string>();
        public Action<string> Failed;
        public int BytesCaptured;

        readonly List<BufferedWaveProvider> buffers = new List<BufferedWaveProvider>();
        readonly List<PlayerHandle> players = new List<PlayerHandle>();
        MMDeviceEnumerator enumerator;
        WasapiLoopbackCapture capture;
        volatile bool running;
        bool disposed;

        public static MirrorSession Start(string sourceId, List<string> targetIds, float volume)
        {
            MirrorSession session = new MirrorSession();
            try
            {
                session.enumerator = new MMDeviceEnumerator();
                MMDevice source = session.enumerator.GetDevice(sourceId);
                AudioOutput.Prepare(source);
                session.capture = new WasapiLoopbackCapture(source);
                session.capture.DataAvailable += session.OnData;
                session.capture.RecordingStopped += session.OnStopped;

                for (int i = 0; i < targetIds.Count; i++)
                {
                    string id = targetIds[i];
                    if (Devices.SameId(id, sourceId)) continue;
                    MMDevice target = null;
                    try
                    {
                        target = session.enumerator.GetDevice(id);
                        BufferedWaveProvider buffer = new BufferedWaveProvider(session.capture.WaveFormat);
                        buffer.DiscardOnBufferOverflow = true;
                        buffer.ReadFully = true;
                        buffer.BufferDuration = TimeSpan.FromMilliseconds(600);
                        PlayerHandle player = AudioOutput.Open(target, buffer, volume, 100);
                        player.Output.PlaybackStopped += session.OnPlaybackStopped;
                        session.buffers.Add(buffer);
                        session.players.Add(player);
                    }
                    catch (Exception ex)
                    {
                        string name = target != null ? target.FriendlyName : id;
                        session.Warnings.Add(name + " was skipped. " + ex.Message);
                    }
                }

                if (session.players.Count == 0)
                {
                    string message = "Could not open the other device.";
                    if (session.Warnings.Count > 0) message = session.Warnings[0];
                    throw new InvalidOperationException(message);
                }

                session.running = true;
                session.capture.StartRecording();
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        public void SetVolume(float volume)
        {
            if (volume < 0f) volume = 0f;
            for (int i = 0; i < players.Count; i++)
            {
                try
                {
                    if (players[i].Volume != null) players[i].Volume.Volume = volume;
                }
                catch
                {
                }
            }
        }

        void OnData(object sender, WaveInEventArgs e)
        {
            if (!running) return;
            if (e.BytesRecorded <= 0) return;
            Interlocked.Add(ref BytesCaptured, e.BytesRecorded);
            for (int i = 0; i < buffers.Count; i++)
            {
                try
                {
                    buffers[i].AddSamples(e.Buffer, 0, e.BytesRecorded);
                }
                catch
                {
                }
            }
        }

        void OnStopped(object sender, StoppedEventArgs e)
        {
            if (!running) return;
            if (e.Exception == null) return;
            Report(e.Exception.Message);
        }

        void OnPlaybackStopped(object sender, StoppedEventArgs e)
        {
            if (!running) return;
            if (e.Exception == null) return;
            Report(e.Exception.Message);
        }

        void Report(string message)
        {
            running = false;
            Action<string> callback = Failed;
            if (callback != null) callback(message);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            running = false;
            if (capture != null)
            {
                try { capture.DataAvailable -= OnData; } catch { }
                try { capture.RecordingStopped -= OnStopped; } catch { }
                try { capture.StopRecording(); } catch { }
                try { capture.Dispose(); } catch { }
                capture = null;
            }
            for (int i = 0; i < players.Count; i++)
            {
                players[i].Dispose();
            }
            players.Clear();
            buffers.Clear();
            if (enumerator != null)
            {
                try { enumerator.Dispose(); } catch { }
                enumerator = null;
            }
        }
    }

    sealed class ToneProvider : IWaveProvider
    {
        readonly WaveFormat format;
        readonly double frequency;
        readonly float gain;
        readonly int totalFrames;
        readonly int fadeFrames;
        int frame;

        public ToneProvider(int sampleRate, int channels, double frequency, float gain, double seconds)
        {
            format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            this.frequency = frequency;
            this.gain = gain;
            totalFrames = (int)(sampleRate * seconds);
            fadeFrames = sampleRate / 80;
            if (fadeFrames < 1) fadeFrames = 1;
        }

        public WaveFormat WaveFormat
        {
            get { return format; }
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            int channels = format.Channels;
            int frameBytes = channels * 4;
            int frames = count / frameBytes;
            int index = offset;
            for (int i = 0; i < frames; i++)
            {
                float sample = 0f;
                if (frame < totalFrames)
                {
                    double env = 1.0;
                    if (frame < fadeFrames) env = frame / (double)fadeFrames;
                    int remain = totalFrames - frame;
                    if (remain < fadeFrames) env = remain / (double)fadeFrames;
                    if (env < 0) env = 0;
                    sample = (float)(Math.Sin(2.0 * Math.PI * frequency * frame / format.SampleRate) * gain * env);
                    frame++;
                }
                for (int c = 0; c < channels; c++)
                {
                    WriteFloat(buffer, index, sample);
                    index += 4;
                }
            }
            return frames * frameBytes;
        }

        static void WriteFloat(byte[] buffer, int offset, float value)
        {
            FloatBits bits = new FloatBits();
            bits.F = value;
            int raw = bits.I;
            buffer[offset] = (byte)raw;
            buffer[offset + 1] = (byte)(raw >> 8);
            buffer[offset + 2] = (byte)(raw >> 16);
            buffer[offset + 3] = (byte)(raw >> 24);
        }
    }

    [StructLayout(LayoutKind.Explicit)]
    struct FloatBits
    {
        [FieldOffset(0)]
        public float F;
        [FieldOffset(0)]
        public int I;
    }

    sealed class Settings
    {
        public int Volume = 100;
        public bool AutoStart = true;
        public bool HasSavedTargets;
        public readonly List<string> Targets = new List<string>();

        public static string FilePath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.txt");
        }

        public static Settings Load()
        {
            Settings settings = new Settings();
            string path = FilePath();
            if (!File.Exists(path)) return settings;
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq < 1) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                if (key == "volume")
                {
                    int volume;
                    if (int.TryParse(val, out volume))
                    {
                        if (volume < 0) volume = 0;
                        if (volume > 100) volume = 100;
                        settings.Volume = volume;
                    }
                }
                else if (key == "autostart")
                {
                    settings.AutoStart = val == "1" || string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);
                }
                else if (key == "target" && val.Length > 0)
                {
                    settings.Targets.Add(val);
                    settings.HasSavedTargets = true;
                }
            }
            return settings;
        }

        public void Save()
        {
            List<string> lines = new List<string>();
            lines.Add("volume=" + Volume.ToString());
            lines.Add(AutoStart ? "autostart=1" : "autostart=0");
            for (int i = 0; i < Targets.Count; i++) lines.Add("target=" + Targets[i]);
            File.WriteAllLines(FilePath(), lines.ToArray());
        }
    }

    static class BluetoothAudio
    {
        public static int EnableHeadphones(List<string> endpointNames)
        {
            if (endpointNames == null || endpointNames.Count == 0) return 0;
            Guid audioSink = new Guid("0000110B-0000-1000-8000-00805F9B34FB");
            int enabled = 0;
            BLUETOOTH_FIND_RADIO_PARAMS radioParams = new BLUETOOTH_FIND_RADIO_PARAMS();
            radioParams.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_FIND_RADIO_PARAMS));
            IntPtr radio;
            IntPtr radioFind = BluetoothFindFirstRadio(ref radioParams, out radio);
            if (radioFind == IntPtr.Zero) return 0;
            try
            {
                do
                {
                    enabled += EnableOnRadio(radio, audioSink, endpointNames);
                    CloseHandle(radio);
                    radio = IntPtr.Zero;
                }
                while (BluetoothFindNextRadio(radioFind, out radio));
            }
            finally
            {
                if (radio != IntPtr.Zero) CloseHandle(radio);
                BluetoothFindRadioClose(radioFind);
            }
            return enabled;
        }

        static int EnableOnRadio(IntPtr radio, Guid audioSink, List<string> endpointNames)
        {
            int enabled = 0;
            BLUETOOTH_DEVICE_SEARCH_PARAMS search = new BLUETOOTH_DEVICE_SEARCH_PARAMS();
            search.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_SEARCH_PARAMS));
            search.fReturnAuthenticated = 1;
            search.fReturnRemembered = 1;
            search.fReturnConnected = 1;
            search.hRadio = radio;
            BLUETOOTH_DEVICE_INFO info = new BLUETOOTH_DEVICE_INFO();
            info.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO));
            IntPtr find = BluetoothFindFirstDevice(ref search, ref info);
            if (find == IntPtr.Zero) return 0;
            try
            {
                do
                {
                    if (Matches(info.szName, endpointNames))
                    {
                        uint result = BluetoothSetServiceState(radio, ref info, ref audioSink, 1);
                        if (result == 0) enabled++;
                    }
                    info = new BLUETOOTH_DEVICE_INFO();
                    info.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO));
                }
                while (BluetoothFindNextDevice(find, ref info));
            }
            finally
            {
                BluetoothFindDeviceClose(find);
            }
            return enabled;
        }

        static bool Matches(string deviceName, List<string> endpointNames)
        {
            if (deviceName == null || deviceName.Trim().Length == 0) return false;
            for (int i = 0; i < endpointNames.Count; i++)
            {
                string endpoint = endpointNames[i];
                if (endpoint == null) continue;
                if (endpoint.IndexOf("Hands-Free", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (endpoint.IndexOf(deviceName, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr phRadio);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        static extern bool BluetoothFindNextRadio(IntPtr hFind, out IntPtr phRadio);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        static extern bool BluetoothFindRadioClose(IntPtr hFind);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS p, ref BLUETOOTH_DEVICE_INFO info);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO info);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO info, ref Guid service, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);

        [StructLayout(LayoutKind.Sequential)]
        struct BLUETOOTH_FIND_RADIO_PARAMS
        {
            public int dwSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public int dwSize;
            public int fReturnAuthenticated;
            public int fReturnRemembered;
            public int fReturnUnknown;
            public int fReturnConnected;
            public int fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEMTIME
        {
            public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct BLUETOOTH_DEVICE_INFO
        {
            public int dwSize;
            public long Address;
            public int ulClassofDevice;
            public int fConnected;
            public int fRemembered;
            public int fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
        }
    }

    [ComVisible(true)]
    public sealed class DeviceWatcher : IMMNotificationClient
    {
        public Action Changed;

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            Fire();
        }

        public void OnDeviceAdded(string deviceId)
        {
            Fire();
        }

        public void OnDeviceRemoved(string deviceId)
        {
            Fire();
        }

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            Fire();
        }

        public void OnPropertyValueChanged(string deviceId, PropertyKey key)
        {
        }

        void Fire()
        {
            Action changed = Changed;
            if (changed != null) changed();
        }
    }

    sealed class MainForm : Form
    {
        readonly Settings settings;
        readonly List<DeviceChoice> items = new List<DeviceChoice>();
        readonly List<DeviceChoice> waiting = new List<DeviceChoice>();
        string defaultId;
        string lastSnapshot;
        bool triedConnect;

        FlowLayoutPanel flow;
        Label titleLabel;
        Label helpLabel;
        Label mainLabel;
        ComboBox mainCombo;
        FlowLayoutPanel mainButtons;
        Label alsoLabel;
        CheckedListBox deviceList;
        Label waitingLabel;
        Label volumeLabel;
        TrackBar volumeSlider;
        CheckBox autoCheck;
        FlowLayoutPanel playButtons;
        Button startButton;
        Button stopButton;
        Label statusLabel;

        bool updating;
        bool sharing;
        bool startedOnce;
        MirrorSession session;
        readonly List<PlayerHandle> beepPlayers = new List<PlayerHandle>();
        MMDeviceEnumerator beepEnumerator;
        MMDeviceEnumerator watchEnumerator;
        DeviceWatcher watcher;
        System.Windows.Forms.Timer beepTimer;
        System.Windows.Forms.Timer refreshTimer;
        System.Windows.Forms.Timer pollTimer;
        bool refreshPosted;

        public MainForm()
        {
            settings = Settings.Load();
            Text = "Dual Listen";
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 10f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 640);
            MinimumSize = new Size(480, 520);
            MaximumSize = new Size(640, 760);
            Icon = (Icon)SystemIcons.Application.Clone();

            flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.FlowDirection = FlowDirection.TopDown;
            flow.WrapContents = false;
            flow.AutoScroll = true;
            flow.Padding = new Padding(18, 14, 18, 16);
            Controls.Add(flow);

            titleLabel = MakeLabel("Wired and Bluetooth together", true, 16f);
            helpLabel = MakeLabel("The song stays on your earphones. Dual Listen copies it to the laptop speakers, and to Bluetooth when those are on. Turn the slider up if the speakers are quiet. No administrator account is required.", false, 10f);
            mainLabel = MakeLabel("Main device. Apps play here.", true, 10f);
            mainCombo = new ComboBox();
            mainCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            mainCombo.SelectedIndexChanged += delegate { if (!updating) FillList(CurrentChecks(), null); };

            mainButtons = new FlowLayoutPanel();
            mainButtons.FlowDirection = FlowDirection.LeftToRight;
            mainButtons.WrapContents = true;
            mainButtons.AutoSize = true;
            mainButtons.Margin = new Padding(0, 4, 0, 8);
            Button useMain = MakeButton("Use as main device", false);
            useMain.Click += delegate { MakeSelectedDefault(); };
            Button settingsButton = MakeButton("Sound settings", false);
            settingsButton.Click += delegate { OpenSoundSettings(); };
            Button refreshButton = MakeButton("Refresh", false);
            refreshButton.Click += delegate { OnDevicesChanged(); };
            Button connectButton = MakeButton("Connect Bluetooth", false);
            connectButton.Click += delegate { ConnectBluetooth(); };
            mainButtons.Controls.Add(useMain);
            mainButtons.Controls.Add(connectButton);
            mainButtons.Controls.Add(settingsButton);
            mainButtons.Controls.Add(refreshButton);

            alsoLabel = MakeLabel("Also play on", true, 10f);
            deviceList = new CheckedListBox();
            deviceList.CheckOnClick = true;
            deviceList.IntegralHeight = false;
            deviceList.Height = 168;
            deviceList.HorizontalScrollbar = true;
            deviceList.ItemCheck += OnItemCheck;
            waitingLabel = MakeLabel("", false, 10f);

            volumeLabel = MakeLabel("Volume on the copied devices: 100%", false, 10f);
            volumeSlider = new TrackBar();
            volumeSlider.Minimum = 0;
            volumeSlider.Maximum = 100;
            volumeSlider.Value = settings.Volume;
            volumeSlider.TickFrequency = 10;
            volumeSlider.AutoSize = false;
            volumeSlider.Height = 42;
            volumeSlider.ValueChanged += delegate { OnVolumeChanged(); };

            autoCheck = new CheckBox();
            autoCheck.Text = "Start sharing when this window opens";
            autoCheck.AutoSize = true;
            autoCheck.Margin = new Padding(0, 8, 0, 8);
            autoCheck.Checked = settings.AutoStart;
            autoCheck.CheckedChanged += delegate
            {
                if (updating) return;
                settings.AutoStart = autoCheck.Checked;
                SaveSettings();
            };

            playButtons = new FlowLayoutPanel();
            playButtons.FlowDirection = FlowDirection.LeftToRight;
            playButtons.WrapContents = true;
            playButtons.AutoSize = true;
            playButtons.Margin = new Padding(0, 0, 0, 10);
            startButton = MakeButton("Start sharing", true);
            startButton.Click += delegate { StartSharing(false); };
            stopButton = MakeButton("Stop", false);
            stopButton.Enabled = false;
            stopButton.Click += delegate
            {
                StopSharing();
                SetStatus("Stopped. Press Start sharing when you want both devices again.", false);
            };
            Button testButton = MakeButton("Test beep", false);
            testButton.Click += delegate { TestBeep(); };
            playButtons.Controls.Add(startButton);
            playButtons.Controls.Add(stopButton);
            playButtons.Controls.Add(testButton);

            statusLabel = MakeLabel("Looking for devices...", false, 10f);

            flow.Controls.Add(titleLabel);
            flow.Controls.Add(helpLabel);
            flow.Controls.Add(mainLabel);
            flow.Controls.Add(mainCombo);
            flow.Controls.Add(mainButtons);
            flow.Controls.Add(alsoLabel);
            flow.Controls.Add(deviceList);
            flow.Controls.Add(waitingLabel);
            flow.Controls.Add(volumeLabel);
            flow.Controls.Add(volumeSlider);
            flow.Controls.Add(autoCheck);
            flow.Controls.Add(playButtons);
            flow.Controls.Add(statusLabel);

            UpdateVolumeLabel();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int x = area.Left + Math.Max(0, (area.Width - Width) / 2);
            int y = area.Top + Math.Max(0, (area.Height - Height) / 2);
            Location = new Point(x, y);
            Reflow();
            SetStatus("Opened Dual Listen. Looking for earphones and speakers...", false);
            Reload(null, null);
            UpdateWaitingLabel();
            SetStatus("Found " + items.Count.ToString() + " device(s). Starting copy...", false);
            if (CurrentChecks().Count > 0) StartSharing(true);
            else SetStatus(WaitingText(), false);
            try
            {
                StartWatch();
            }
            catch
            {
            }
            startedOnce = true;
            pollTimer = new System.Windows.Forms.Timer();
            pollTimer.Interval = 2000;
            pollTimer.Tick += delegate { PollDevices(); };
            pollTimer.Start();
            System.Windows.Forms.Timer btTimer = new System.Windows.Forms.Timer();
            btTimer.Interval = 400;
            btTimer.Tick += delegate
            {
                btTimer.Stop();
                btTimer.Dispose();
                if (triedConnect) return;
                triedConnect = true;
                ConnectBluetoothQuiet();
                if (!sharing) Reload(SelectedMainId(), CurrentChecks().Count == 0 ? null : CurrentChecks());
            };
            btTimer.Start();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Reflow();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (pollTimer != null) pollTimer.Stop();
            if (refreshTimer != null) refreshTimer.Stop();
            StopBeep();
            StopSharing();
            SaveSettings();
            if (watchEnumerator != null && watcher != null)
            {
                try { watchEnumerator.UnregisterEndpointNotificationCallback(watcher); } catch { }
            }
            if (watchEnumerator != null)
            {
                try { watchEnumerator.Dispose(); } catch { }
                watchEnumerator = null;
            }
            base.OnFormClosing(e);
        }

        Label MakeLabel(string text, bool bold, float size)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.MaximumSize = new Size(480, 0);
            label.Margin = new Padding(0, 0, 0, 6);
            label.Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
            return label;
        }

        Button MakeButton(string text, bool primary)
        {
            Button button = new Button();
            button.Text = text;
            button.AutoSize = true;
            button.Margin = new Padding(0, 0, 8, 8);
            button.Padding = new Padding(10, 6, 10, 6);
            if (primary)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = Color.FromArgb(0, 102, 204);
                button.ForeColor = Color.White;
                button.FlatAppearance.BorderSize = 0;
            }
            return button;
        }

        void Reflow()
        {
            if (flow == null || titleLabel == null) return;
            int width = flow.ClientSize.Width - flow.Padding.Horizontal - 8;
            if (width < 260) width = 260;
            SetWrap(titleLabel, width);
            SetWrap(helpLabel, width);
            SetWrap(mainLabel, width);
            SetWrap(alsoLabel, width);
            SetWrap(waitingLabel, width);
            SetWrap(volumeLabel, width);
            SetWrap(statusLabel, width);
            mainCombo.Width = width;
            deviceList.Width = width;
            volumeSlider.Width = width;
            mainButtons.Width = width;
            playButtons.Width = width;
            autoCheck.MaximumSize = new Size(width, 0);
        }

        static void SetWrap(Label label, int width)
        {
            label.MaximumSize = new Size(width, 0);
        }

        void Reload(string preferMain, List<string> checks)
        {
            updating = true;
            try
            {
                items.Clear();
                waiting.Clear();
                List<DeviceChoice> found = Devices.List(out defaultId);
                for (int i = 0; i < found.Count; i++) items.Add(found[i]);

                mainCombo.Items.Clear();
                DeviceChoice preferred = Devices.PreferredMain(items, preferMain ?? defaultId);
                int select = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    mainCombo.Items.Add(items[i]);
                    if (preferred != null && Devices.SameId(items[i].Id, preferred.Id)) select = i;
                }
                if (mainCombo.Items.Count > 0) mainCombo.SelectedIndex = select;
            }
            catch (Exception ex)
            {
                SetStatus("Could not list playback devices. " + ex.Message, true);
            }
            finally
            {
                updating = false;
            }

            if (checks == null) checks = new List<string>();
            FillList(checks, null);
            if (CurrentChecks().Count == 0)
            {
                FillList(Devices.PickCopies(SelectedMain(), items), null);
            }
            lastSnapshot = LiveSnapshot();
            UpdateWaitingLabel();
            if (items.Count == 0)
            {
                SetStatus("No playback devices are connected.", true);
            }
            else if (!sharing && startedOnce && CurrentChecks().Count > 0)
            {
                SetStatus("Press Start sharing to play on both devices.", false);
            }
        }

        static int WaitOrder(DeviceChoice item)
        {
            string upper = item.Name.ToUpperInvariant();
            if (upper.IndexOf("REALME") >= 0) return 0;
            if (upper.IndexOf("BUD") >= 0) return 1;
            if (item.Kind == DevKind.Wired) return 2;
            return 3;
        }

        static bool ShowWhileWaiting(DeviceChoice item)
        {
            if (item.Kind == DevKind.HandsFree) return false;
            if (item.Kind == DevKind.Bluetooth)
            {
                return item.Name.IndexOf("Bud", StringComparison.OrdinalIgnoreCase) >= 0
                    || item.Name.IndexOf("Headphone", StringComparison.OrdinalIgnoreCase) >= 0
                    || item.Name.IndexOf("Headset", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            if (item.Kind == DevKind.Wired)
            {
                return item.Name.IndexOf("Headphone", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            return false;
        }

        void StartWatch()
        {
            watchEnumerator = new MMDeviceEnumerator();
            watcher = new DeviceWatcher();
            watcher.Changed = delegate { ScheduleRefresh(); };
            watchEnumerator.RegisterEndpointNotificationCallback(watcher);
        }

        void ScheduleRefresh()
        {
            if (IsDisposed) return;
            if (refreshPosted) return;
            refreshPosted = true;
            BeginInvoke((Action)delegate
            {
                if (refreshTimer == null)
                {
                    refreshTimer = new System.Windows.Forms.Timer();
                    refreshTimer.Interval = 500;
                    refreshTimer.Tick += delegate
                    {
                        refreshTimer.Stop();
                        refreshPosted = false;
                        OnDevicesChanged();
                    };
                }
                refreshTimer.Stop();
                refreshTimer.Start();
            });
        }

        void PollDevices()
        {
            if (sharing) return;
            string now;
            try
            {
                now = LiveSnapshot();
            }
            catch
            {
                return;
            }
            if (now == lastSnapshot) return;
            OnDevicesChanged();
        }

        static string LiveSnapshot()
        {
            string def;
            List<DeviceChoice> active = Devices.List(out def);
            string text = def ?? "";
            for (int i = 0; i < active.Count; i++) text = text + "|" + active[i].Id;
            return text;
        }

        void OnDevicesChanged()
        {
            string main = SelectedMainId();
            List<string> checks = CurrentChecks();
            Reload(main, checks.Count == 0 ? null : checks);
            UpdateWaitingLabel();
            if (sharing)
            {
                if (SelectedMainId() == null)
                {
                    StopSharing();
                    SetStatus(WaitingText(), true);
                }
                return;
            }
            if (autoCheck.Checked && CurrentChecks().Count > 0) StartSharing(true);
            else SetStatus(WaitingText(), false);
        }

        void ConnectBluetooth()
        {
            int enabled = ConnectBluetoothQuiet();
            Reload(SelectedMainId(), CurrentChecks().Count == 0 ? null : CurrentChecks());
            if (CurrentChecks().Count > 0 && autoCheck.Checked)
            {
                StartSharing(true);
                return;
            }
            if (enabled > 0) SetStatus("Connecting Bluetooth. It should appear in a few seconds.", false);
            else SetStatus(WaitingText(), false);
        }

        int ConnectBluetoothQuiet()
        {
            List<string> names = new List<string>();
            for (int i = 0; i < waiting.Count; i++)
            {
                if (waiting[i].Kind == DevKind.Bluetooth) names.Add(waiting[i].Name);
            }
            if (names.Count == 0) return 0;
            try
            {
                return BluetoothAudio.EnableHeadphones(names);
            }
            catch
            {
                return 0;
            }
        }

        void UpdateWaitingLabel()
        {
            if (waiting.Count == 0)
            {
                waitingLabel.Text = "Every listed device is connected.";
                waitingLabel.Visible = true;
                return;
            }
            waitingLabel.Text = "Not connected yet: " + JoinWaiting() + ".";
            waitingLabel.Visible = true;
        }

        string JoinWaiting()
        {
            List<string> names = new List<string>();
            for (int i = 0; i < waiting.Count && names.Count < 4; i++) names.Add(ShortName(waiting[i]));
            return string.Join(", ", names.ToArray());
        }

        static string ShortName(DeviceChoice item)
        {
            if (item.Kind == DevKind.Wired) return "wired headphones";
            int open = item.Name.IndexOf('(');
            int close = item.Name.LastIndexOf(')');
            if (open >= 0 && close > open)
            {
                string inner = item.Name.Substring(open + 1, close - open - 1);
                if (inner.IndexOf('(') < 0) return inner;
            }
            return item.Name;
        }

        string WaitingText()
        {
            string mainName = "The current output";
            DeviceChoice main = SelectedMain();
            if (main != null) mainName = main.Name;
            string text = mainName + " is on.";
            List<string> buds = new List<string>();
            bool jack = false;
            bool earbuds = false;
            for (int i = 0; i < waiting.Count; i++)
            {
                if (waiting[i].Kind != DevKind.Bluetooth) continue;
                string upper = waiting[i].Name.ToUpperInvariant();
                if (upper.IndexOf("REALME") >= 0 || upper.IndexOf("BUD") >= 0) earbuds = true;
            }
            for (int i = 0; i < waiting.Count; i++)
            {
                if (waiting[i].Kind == DevKind.Wired) jack = true;
                if (waiting[i].Kind != DevKind.Bluetooth || buds.Count >= 2) continue;
                string upper = waiting[i].Name.ToUpperInvariant();
                bool earbud = upper.IndexOf("REALME") >= 0 || upper.IndexOf("BUD") >= 0;
                if (earbuds && !earbud) continue;
                if (upper.IndexOf("REALME") >= 0) buds.Insert(0, ShortName(waiting[i]));
                else buds.Add(ShortName(waiting[i]));
            }
            if (buds.Count > 0)
            {
                text = text + " Turn on " + string.Join(" or ", buds.ToArray()) + ". If they are already on, press Connect Bluetooth, or open Sound settings and choose them once.";
            }
            if (jack)
            {
                text = text + " The headphone jack is empty, so the laptop speakers are the wired output until you plug headphones in.";
            }
            if (buds.Count == 0 && !jack)
            {
                text = text + " Connect a second playback device and both will play the same sound.";
            }
            return text;
        }

        void FillList(List<string> checks, string autoId)
        {
            updating = true;
            try
            {
                string mainId = SelectedMainId();
                deviceList.Items.Clear();
                for (int i = 0; i < items.Count; i++)
                {
                    DeviceChoice item = items[i];
                    if (Devices.SameId(item.Id, mainId)) continue;
                    bool check = autoId != null && Devices.SameId(item.Id, autoId);
                    if (!check && checks != null)
                    {
                        for (int c = 0; c < checks.Count; c++)
                        {
                            if (Devices.SameId(checks[c], item.Id)) check = true;
                        }
                    }
                    deviceList.Items.Add(item, check);
                }
                deviceList.Height = deviceList.Items.Count == 0 ? 8 : Math.Min(168, 12 + deviceList.Items.Count * 28);
                deviceList.Visible = deviceList.Items.Count > 0;
            }
            finally
            {
                updating = false;
            }
        }

        void OnItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (updating) return;
            if (sharing)
            {
                e.NewValue = e.CurrentValue;
                return;
            }
            DeviceChoice item = deviceList.Items[e.Index] as DeviceChoice;
            if (item != null && item.Kind == DevKind.HandsFree && e.NewValue == CheckState.Checked)
            {
                DialogResult answer = MessageBox.Show(this,
                    "Call mode sounds like a phone call and can switch the earbuds out of music mode. The Headphones entry is the one to use for music.\r\n\r\nCheck call mode anyway?",
                    "Dual Listen",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes) e.NewValue = CheckState.Unchecked;
            }
        }

        void MakeSelectedDefault()
        {
            string id = SelectedMainId();
            if (id == null) return;
            string error;
            if (!AudioPolicy.TrySetDefault(id, out error))
            {
                SetStatus(error, true);
                return;
            }
            defaultId = id;
            SetStatus(SelectedMain().Name + " is now the Windows playback device. If a video was already playing, pause it and play it again.", false);
        }

        static void OpenSoundSettings()
        {
            System.Diagnostics.Process.Start("ms-settings:sound");
        }

        void StartSharing(bool automatic)
        {
            if (session != null) return;
            string mainId = SelectedMainId();
            if (mainId == null)
            {
                SetStatus("No playback device was found. Connect one and press Refresh.", true);
                return;
            }

            List<string> targets = CurrentChecks();
            if (targets.Count == 0)
            {
                FillList(Devices.PickCopies(SelectedMain(), items), null);
                targets = CurrentChecks();
            }
            if (targets.Count == 0)
            {
                SetStatus(WaitingText(), false);
                return;
            }

            float copyVolume = CopyGain(mainId, Volume());
            BoostSpeakers();
            SetStatus("Starting copy from " + NameOf(mainId) + " to " + JoinNames(targets) + "...", false);

            try
            {
                MirrorSession created = MirrorSession.Start(mainId, targets, copyVolume);
                created.Failed = delegate(string msg)
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)delegate { OnSessionFailed(msg); });
                };
                session = created;
                sharing = true;
                Text = "Dual Listen — sharing";
                startButton.Enabled = false;
                stopButton.Enabled = true;
                mainCombo.Enabled = false;
                deviceList.Enabled = false;
                string text = "Copying the song from " + NameOf(mainId) + " to " + JoinNames(targets) + ". Earphones stay as they are. Turn the slider up if the laptop speakers are still quiet.";
                if (created.Warnings.Count > 0)
                {
                    text = text + " " + created.Warnings[0];
                }
                SetStatus(text, false);
                SaveSettings();
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message, true);
            }
        }

        void OnSessionFailed(string message)
        {
            StopSharing();
            SetStatus("Sharing stopped. " + message, true);
        }

        void StopSharing()
        {
            MirrorSession current = session;
            session = null;
            sharing = false;
            if (current != null)
            {
                current.Failed = null;
                current.Dispose();
            }
            Text = "Dual Listen";
            startButton.Enabled = true;
            stopButton.Enabled = false;
            mainCombo.Enabled = true;
            deviceList.Enabled = true;
        }

        void TestBeep()
        {
            StopBeep();
            List<string> ids = new List<string>();
            string mainId = SelectedMainId();
            if (mainId != null) ids.Add(mainId);
            if (session == null)
            {
                List<string> checks = CurrentChecks();
                for (int i = 0; i < checks.Count; i++)
                {
                    DeviceChoice choice = Devices.Find(items, checks[i]);
                    if (choice != null && choice.Kind == DevKind.HandsFree) continue;
                    ids.Add(checks[i]);
                }
            }

            List<string> played = new List<string>();
            List<string> errors = new List<string>();
            beepEnumerator = new MMDeviceEnumerator();
            for (int i = 0; i < ids.Count; i++)
            {
                bool duplicate = false;
                for (int j = 0; j < i; j++)
                {
                    if (Devices.SameId(ids[j], ids[i])) duplicate = true;
                }
                if (duplicate) continue;
                MMDevice device = null;
                try
                {
                    device = beepEnumerator.GetDevice(ids[i]);
                    ToneProvider tone = new ToneProvider(48000, 2, 523.25, 0.16f, 0.55);
                    PlayerHandle player = AudioOutput.Open(device, tone, 0.9f, 80);
                    beepPlayers.Add(player);
                    played.Add(device.FriendlyName);
                }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                }
            }

            if (beepTimer == null)
            {
                beepTimer = new System.Windows.Forms.Timer();
                beepTimer.Tick += delegate { StopBeep(); };
            }
            beepTimer.Interval = 900;
            beepTimer.Start();

            if (played.Count == 0)
            {
                string message = "Could not play the test beep.";
                if (errors.Count > 0) message = errors[0];
                SetStatus(message, true);
                return;
            }
            string status = "Played a short beep on " + string.Join(" and ", played.ToArray()) + ".";
            if (session != null) status = status + " The copy should follow onto the other device.";
            if (errors.Count > 0) status = status + " " + errors[0];
            SetStatus(status, errors.Count > 0);
        }

        void StopBeep()
        {
            if (beepTimer != null) beepTimer.Stop();
            for (int i = 0; i < beepPlayers.Count; i++) beepPlayers[i].Dispose();
            beepPlayers.Clear();
            if (beepEnumerator != null)
            {
                try { beepEnumerator.Dispose(); } catch { }
                beepEnumerator = null;
            }
        }

        void OnVolumeChanged()
        {
            UpdateVolumeLabel();
            if (session != null) session.SetVolume(CopyGain(SelectedMainId(), Volume()));
            settings.Volume = volumeSlider.Value;
        }

        void BoostSpeakers()
        {
            MMDeviceEnumerator enumerator = null;
            try
            {
                enumerator = new MMDeviceEnumerator();
                MMDeviceCollection all = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                for (int i = 0; i < all.Count; i++)
                {
                    MMDevice device = all[i];
                    if (device.FriendlyName.IndexOf("Speaker", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        AudioOutput.Prepare(device);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (enumerator != null) enumerator.Dispose();
            }
        }

        float CopyGain(string sourceId, float slider)
        {
            float gain = slider;
            if (sourceId == null) return gain;
            MMDeviceEnumerator enumerator = null;
            try
            {
                enumerator = new MMDeviceEnumerator();
                MMDevice source = enumerator.GetDevice(sourceId);
                float endpoint = source.AudioEndpointVolume.MasterVolumeLevelScalar;
                if (endpoint > 0.05f && endpoint < 0.9f) gain = gain / endpoint;
                if (gain > 8f) gain = 8f;
            }
            catch
            {
            }
            finally
            {
                if (enumerator != null) enumerator.Dispose();
            }
            return gain;
        }

        void UpdateVolumeLabel()
        {
            volumeLabel.Text = "Volume on the copied devices: " + volumeSlider.Value.ToString() + "%";
        }

        float Volume()
        {
            return volumeSlider.Value / 100f;
        }

        List<string> CurrentChecks()
        {
            List<string> ids = new List<string>();
            foreach (object item in deviceList.CheckedItems)
            {
                DeviceChoice choice = item as DeviceChoice;
                if (choice != null) ids.Add(choice.Id);
            }
            return ids;
        }

        string SelectedMainId()
        {
            DeviceChoice choice = SelectedMain();
            if (choice == null) return null;
            return choice.Id;
        }

        DeviceChoice SelectedMain()
        {
            return mainCombo.SelectedItem as DeviceChoice;
        }

        string NameOf(string id)
        {
            DeviceChoice choice = Devices.Find(items, id);
            if (choice == null) return "the main device";
            return choice.Name;
        }

        string JoinNames(List<string> ids)
        {
            List<string> names = new List<string>();
            for (int i = 0; i < ids.Count; i++) names.Add(NameOf(ids[i]));
            return string.Join(" and ", names.ToArray());
        }

        void SaveSettings()
        {
            settings.Volume = volumeSlider.Value;
            settings.AutoStart = autoCheck.Checked;
            settings.Targets.Clear();
            List<string> checks = CurrentChecks();
            for (int i = 0; i < checks.Count; i++) settings.Targets.Add(checks[i]);
            settings.HasSavedTargets = settings.Targets.Count > 0;
            try { settings.Save(); } catch { }
        }

        void SetStatus(string text, bool error)
        {
            statusLabel.Text = text;
            statusLabel.ForeColor = error ? Color.FromArgb(170, 30, 30) : (sharing ? Color.FromArgb(16, 110, 48) : Color.FromArgb(32, 32, 32));
            try
            {
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "status.txt"), (error ? "ERROR: " : "OK: ") + text);
            }
            catch
            {
            }
        }
    }

    static class Checker
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AttachConsole(int processId);

        public static int Run()
        {
            try { AttachConsole(-1); } catch { }
            List<string> lines = new List<string>();
            int code = 0;
            try
            {
                string defaultId;
                List<DeviceChoice> items = Devices.List(out defaultId);
                lines.Add("default=" + (defaultId == null ? "(none)" : defaultId));
                for (int i = 0; i < items.Count; i++)
                {
                    DeviceChoice item = items[i];
                    string mark = Devices.SameId(item.Id, defaultId) ? " DEFAULT" : "";
                    lines.Add(item.Kind.ToString() + mark + " | " + item.Name + " | " + item.Id);
                }

                DeviceChoice main = Devices.Find(items, defaultId);
                if (main == null && items.Count > 0) main = items[0];
                DeviceChoice other = Devices.PickCounterpart(main, items);
                if (main == null || other == null)
                {
                    lines.Add("ERROR: need two playback devices");
                    code = 1;
                }
                else
                {
                    lines.Add("mirror=" + main.Name + " -> " + other.Name);
                    string policyError;
                    bool policy = AudioPolicy.TrySetDefault(main.Id, out policyError);
                    lines.Add(policy ? "policy=ok" : "policy=FAIL " + policyError);

                    List<string> targets = new List<string>();
                    targets.Add(other.Id);
                    MirrorSession session = null;
                    try
                    {
                        session = MirrorSession.Start(main.Id, targets, 0f);
                        Thread.Sleep(500);
                        lines.Add("bytes=" + session.BytesCaptured.ToString());
                        if (session.Warnings.Count > 0) lines.Add("warn=" + session.Warnings[0]);
                        if (session.BytesCaptured <= 0) lines.Add("note=opened, no audio packets yet");
                        lines.Add("mirror-open=ok");
                    }
                    catch (Exception ex)
                    {
                        lines.Add("ERROR: " + ex.Message);
                        code = 1;
                    }
                    finally
                    {
                        if (session != null) session.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                lines.Add("ERROR: " + ex.ToString());
                code = 1;
            }

            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "check-result.txt");
            File.WriteAllLines(path, lines.ToArray());
            for (int i = 0; i < lines.Count; i++)
            {
                try { Console.WriteLine(lines[i]); } catch { }
            }
            return code;
        }
    }
}
