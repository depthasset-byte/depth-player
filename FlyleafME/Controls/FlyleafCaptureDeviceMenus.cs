using System.Windows.Controls;
using static Flyleaf.Controls.WPF.FlyleafMenuItems;

namespace Flyleaf.Controls.WPF;

/// <summary>Shared capture input choices using FlyleafLib's device enumeration and format URLs.</summary>
internal static class FlyleafCaptureDeviceMenus
{
    internal static void Populate(ItemsControl menu, bool video, Func<bool> canOpen, Action<string> open)
    {
        menu.Items.Clear();
        if (!canOpen()) { Add(menu, "캡처 입력을 사용할 수 없음", null); return; }
        if (!video && Engine.Config.DisableAudio) { Add(menu, "오디오 엔진이 꺼져 있음", null); return; }

        void AddInput(ItemsControl parent, string label, string? url) =>
            Add(parent, label, string.IsNullOrWhiteSpace(url) ? null : () => { if (canOpen()) open(url); });

        try
        {
            if (video)
            {
                Engine.Video.RefreshCapDevices();
                foreach (var device in Engine.Video.CapDevices)
                {
                    if (device.Streams is not { Count: > 0 } formats)
                    {
                        AddInput(menu, device.FriendlyName, device.Url);
                        continue;
                    }

                    var group = Group(menu, device.FriendlyName);
                    if (!string.IsNullOrWhiteSpace(device.Url))
                    {
                        AddInput(group, "기본 형식", device.Url);
                        Separator(group);
                    }
                    foreach (var format in formats) AddInput(group, format.ToString(), format.Url);
                }
            }
            else
            {
                Engine.Audio.RefreshCapDevices();
                foreach (var device in Engine.Audio.CapDevices) AddInput(menu, device.FriendlyName, device.Url);
            }

            if (!menu.HasItems) Add(menu, "캡처 장치 없음", null);
        }
        catch (Exception ex)
        {
            menu.Items.Clear();
            Add(menu, "캡처 장치 목록을 가져올 수 없음", null).ToolTip = ex.Message;
        }
    }
}
