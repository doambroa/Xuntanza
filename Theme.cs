using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Xuntanza.Audio;

namespace Xuntanza
{
    public static class Theme
    {
        public static SolidColorBrush B(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }

        public static readonly SolidColorBrush Bg = B("#14161E");
        public static readonly SolidColorBrush Panel = B("#1C1F2A");
        public static readonly SolidColorBrush Node = B("#252938");
        public static readonly SolidColorBrush NodeBorder = B("#343A4E");
        public static readonly SolidColorBrush Dim = B("#9AA0B4");
        public static readonly SolidColorBrush Faint = B("#5C6278");
        public static readonly SolidColorBrush Hover = B("#2E3345");
        public static readonly SolidColorBrush Danger = B("#FF5A6A");
        public static readonly SolidColorBrush Gold = B("#FFC94D");
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        public const string IcoMic = "", IcoApp = "", IcoSpeaker = "", IcoHead = "",
            IcoClose = "", IcoRefresh = "", IcoMute = "", IcoVol = "", IcoAdd = "",
            IcoWarn = "", IcoInfo = "", IcoLive = "";

        public static SolidColorBrush KindColor(NodeKind k) => k switch
        {
            NodeKind.Mic => B("#FF7A5A"),
            NodeKind.App => B("#5AC8FF"),
            NodeKind.Loopback => B("#B48CFF"),
            _ => B("#8CE07A"),
        };

        public static string KindIcon(NodeKind k) => k switch
        {
            NodeKind.Mic => IcoMic, NodeKind.App => IcoApp, NodeKind.Loopback => IcoSpeaker, _ => IcoHead
        };

        private static ControlTemplate _btn, _flat;
        public static Button Button(string text, bool primary)
        {
            _btn ??= (ControlTemplate)XamlReader.Parse(@"
<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <Border x:Name='b' Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}'
          xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
    <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.85'/></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.7'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");
            return new Button
            {
                Content = text, Template = _btn, Cursor = System.Windows.Input.Cursors.Hand,
                Background = primary ? B("#4C7DFF") : B("#2E3345"), Foreground = Brushes.White,
                Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(8, 0, 0, 0),
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
        }

        /// <summary>Botón plano (fila de lista, icono).</summary>
        public static Button Flat(object content, double pad = 6)
        {
            _flat ??= (ControlTemplate)XamlReader.Parse(@"
<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Border x:Name='b' Background='Transparent' CornerRadius='6' Padding='{TemplateBinding Padding}'>
    <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#2E3345'/></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Background' Value='#3A4058'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.45'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");
            return new Button
            {
                Content = content, Template = _flat, Padding = new Thickness(pad), Foreground = Brushes.White,
                Cursor = System.Windows.Input.Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0)
            };
        }

        public static TextBlock Icon(string glyph, double size = 14, Brush fg = null) => new TextBlock
        {
            Text = glyph, FontFamily = Icons, FontSize = size, Foreground = fg ?? Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        };

        private static Style _slider;
        public static Style SliderStyle => _slider ??= (Style)XamlReader.Parse(@"
<Style TargetType='Slider' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='Slider'>
        <Grid Background='Transparent' Height='22'>
          <Border Height='4' CornerRadius='2' Background='#3A4058' VerticalAlignment='Center'/>
          <Track x:Name='PART_Track' VerticalAlignment='Center'>
            <Track.DecreaseRepeatButton>
              <RepeatButton Command='Slider.DecreaseLarge' Focusable='False' Height='4'>
                <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'>
                  <Border Background='{Binding Tag, RelativeSource={RelativeSource AncestorType=Slider}}' CornerRadius='2'/>
                </ControlTemplate></RepeatButton.Template>
              </RepeatButton>
            </Track.DecreaseRepeatButton>
            <Track.IncreaseRepeatButton>
              <RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>
                <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>
              </RepeatButton>
            </Track.IncreaseRepeatButton>
            <Track.Thumb>
              <Thumb Width='14' Height='14'>
                <Thumb.Template><ControlTemplate TargetType='Thumb'>
                  <Ellipse Fill='White' Stroke='#14161E' StrokeThickness='2'/>
                </ControlTemplate></Thumb.Template>
              </Thumb>
            </Track.Thumb>
          </Track>
        </Grid>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>");
    }
}
