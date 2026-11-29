using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Devices;
using PKForge.App.Theme;

namespace PKForge.App.Views;

/// <summary>
/// The status strip's battery: the device's real charge as a filled cell and a percentage, green,
/// then gold under 50% and red under 20%, with a "+" while charging. A PC without a battery shows
/// nothing; a device that will not say keeps the empty outline. It follows the battery while shown.
/// </summary>
public static class BatteryIndicator
{
    private const double CellWidth = 22, CellHeight = 12, InnerWidth = 16;

    public static View Create()
    {
        var fill = new BoxView { HorizontalOptions = LayoutOptions.Start, Margin = new Thickness(1), WidthRequest = 0 };
        var cell = new Border
        {
            WidthRequest = CellWidth, HeightRequest = CellHeight, StrokeThickness = 2, Stroke = UiTokens.InkSoft,
            StrokeShape = new RoundRectangle { CornerRadius = 2 }, VerticalOptions = LayoutOptions.Center,
            Content = fill,
        };
        var percent = new Label
        {
            FontFamily = DsChrome.PixelFont, FontSize = UiTokens.TextBody, TextColor = UiTokens.InkSoft,
            VerticalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center,
        };
        var row = new HorizontalStackLayout
        {
            Spacing = 6, HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Center,
            Children = { percent, cell },
        };

        void Show()
        {
            BatteryState state;
            double level;
            try
            {
                state = Battery.Default.State;
                level = Battery.Default.ChargeLevel;
            }
            catch (Exception error) when (error is FeatureNotSupportedException or PermissionException or InvalidOperationException)
            {
                percent.Text = "";
                fill.WidthRequest = 0;
                return;
            }
            if (state == BatteryState.NotPresent)
            {
                row.IsVisible = false; // a desktop on mains power
                return;
            }
            row.IsVisible = true;
            if (level < 0)
            {
                percent.Text = "";
                fill.WidthRequest = 0;
                return;
            }
            var whole = (int)Math.Round(Math.Clamp(level, 0, 1) * 100);
            var charging = state is BatteryState.Charging or BatteryState.Full;
            percent.Text = (charging ? "+" : "") + $"{whole}%";
            fill.WidthRequest = Math.Max(1, InnerWidth * whole / 100.0);
            fill.Color = whole < 20 ? UiTokens.Bad : whole < 50 ? UiTokens.Warn : UiTokens.Green;
        }

        void Changed(object? sender, BatteryInfoChangedEventArgs e) => MainThread.BeginInvokeOnMainThread(Show);
        var listening = false;
        row.Loaded += (_, _) =>
        {
            Show();
            if (listening) return;
            try
            {
                Battery.Default.BatteryInfoChanged += Changed;
                listening = true;
            }
            catch (Exception error) when (error is FeatureNotSupportedException or PermissionException or InvalidOperationException) { }
        };
        row.Unloaded += (_, _) =>
        {
            if (!listening) return;
            Battery.Default.BatteryInfoChanged -= Changed;
            listening = false;
        };
        Show();
        return row;
    }
}
