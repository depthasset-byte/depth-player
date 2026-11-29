using System.ComponentModel;
using System.Runtime.InteropServices;

using FlyleafLib;

namespace Flyleaf;

// Su플레이어: 제목줄 "Su플레이어" 옆에 지금 소리가 나가는 곳이 스피커인지 헤드셋인지 표시
public partial class MainWindow
{
    void InitializeSuAudioOutput()
    {
        if (Engine.Audio is INotifyPropertyChanged engineAudio)
            engineAudio.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(UpdateSuAudioOutput);
        Player.Audio.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Player.Audio.Device)) Dispatcher.BeginInvoke(UpdateSuAudioOutput); };
        UpdateSuAudioOutput();
    }

    void UpdateSuAudioOutput()
    {
        try
        {
            if (Engine.Audio == null || Engine.Audio.Failed) { AudioOutputText.Text = ""; return; }
            var device = Player.Audio.Device;
            // "기본 장치"를 쓰는 중이면 Windows의 현재 기본 출력 장치를 봄
            string? id = device == null || device.Id == "0" ? Engine.Audio.CurrentDevice.Id : device.Id;
            string name = device == null || device.Id == "0" ? Engine.Audio.CurrentDevice.Name : device.Name;
            bool headset = AudioEndpointForm.IsHeadset(id, name);
            AudioOutputIcon.Text = headset ? "" : "";
            AudioOutputText.Text = headset ? "헤드셋" : "스피커";
            AudioOutputPanel.ToolTip = $"오디오 출력: {name}";
        }
        catch { AudioOutputText.Text = ""; }
    }

    /// <summary>오디오 출력 장치의 형태(FormFactor)를 Windows에서 읽음. 못 읽으면 이름으로 추측.</summary>
    static class AudioEndpointForm
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, out IntPtr instance);
            int OpenPropertyStore(int access, out IPropertyStore store);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            int GetCount(out int count);
            int GetAt(int index, out PropertyKey key);
            int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid fmtid; public int pid; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public uint uintVal; }

        // PKEY_AudioEndpoint_FormFactor
        static readonly Guid FormFactorKey = new("1da5d803-d492-4edd-8c23-e0c0ffee7f0e");
        const int Headphones = 3, Headset = 5, Handset = 6;

        internal static bool IsHeadset(string? id, string? name)
        {
            try
            {
                if (!string.IsNullOrEmpty(id) && id != "0")
                {
                    var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                    try
                    {
                        if (enumerator.GetDevice(id, out var device) == 0 && device != null)
                            try
                            {
                                if (device.OpenPropertyStore(0, out var store) == 0 && store != null)
                                    try
                                    {
                                        var key = new PropertyKey { fmtid = FormFactorKey, pid = 0 };
                                        if (store.GetValue(ref key, out var value) == 0 && value.vt == 19 /* VT_UI4 */)
                                            return value.uintVal is Headphones or Headset or Handset;
                                    }
                                    finally { Marshal.ReleaseComObject(store); }
                            }
                            finally { Marshal.ReleaseComObject(device); }
                    }
                    finally { Marshal.ReleaseComObject(enumerator); }
                }
            }
            catch { }
            name ??= "";
            return System.Text.RegularExpressions.Regex.IsMatch(name, "헤드셋|헤드폰|이어폰|Headset|Headphone|Earphone|Buds|AirPods|Hands-Free|핸즈프리", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
    }
}
