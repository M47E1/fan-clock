using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FanClock
{
    internal static class UiTheme
    {
        internal static readonly SolidColorBrush Base = Paint("#0B1112"), Surface = Paint("#141F21"), Rim = Paint("#203235"),
            Well = Paint("#0E1719"), Edge = Paint("#1B2B2E"), Active = Paint("#203734"), Dim = Paint("#89A19E"),
            Green = Paint("#C8FA8E"), Blue = Paint("#9AD1E8"), Gold = Paint("#ECCB8E"), Ink = Paint("#EDF4F1"),
            Sage = Paint("#D4E7CE"), Forest = Paint("#112B22"), Moss = Paint("#3E5D50"), GridInk = Paint("#1A2B2E");
        internal static readonly FontFamily Font = new FontFamily("Segoe UI, Microsoft YaHei UI");

        internal static readonly ImageSource AppIcon = LoadIcon();

        private static ImageSource LoadIcon()
        {
            using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(Program).Assembly.Location))
            {
                if (icon == null) return null;
                var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                    icon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
        }

        internal static SolidColorBrush Paint(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        internal static void TypographyFor(FrameworkElement root)
        {
            root.UseLayoutRounding = root.SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
            System.Windows.Documents.Typography.SetNumeralAlignment(root, FontNumeralAlignment.Tabular);
            System.Windows.Documents.TextElement.SetFontFamily(root, Font);
            System.Windows.Documents.TextElement.SetFontSize(root,13);
        }

        internal static LinearGradientBrush Fade(SolidColorBrush ink, byte alpha)
        {
            var top = ink.Color;
            top.A = alpha;
            var bottom = top;
            bottom.A = 0;
            return new LinearGradientBrush(top, bottom, 90);
        }

        internal static DoubleAnimation Ease(double from, double to, int ms)
        {
            var animation = new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(ms)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(animation,30);
            return animation;
        }

        internal static Button Arrows(bool expand, Action click)
        {
            var b = MainWindow.Btn("",click,!expand);
            b.Width = b.Height = 32;
            b.Padding = new Thickness(0);
            if (expand) { b.Foreground = Green; b.Background = Active; }
            b.Content = new System.Windows.Shapes.Path {
                Data = Geometry.Parse(expand
                    ? "M8,8 L2,2 M2,8 V2 H8 M12,12 L18,18 M12,18 H18 V12"
                    : "M2,2 L8,8 M2,8 H8 V2 M18,18 L12,12 M12,18 V12 H18"),
                Width = 20, Height = 20, Stroke = b.Foreground, StrokeThickness = 1.85,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            };
            b.ToolTip = expand ? "回到主窗口" : "切换到桌面小窗";
            AutomationProperties.SetName(b,expand ? "回到主窗口" : "小窗化");
            return b;
        }

        internal static Border Fan(bool inverse)
        {
            var glyph = new Canvas { Width = 24, Height = 24 };
            var blade = Geometry.Parse("M10.3,9.1 C6,3.7 13,-0.3 19.6,5.7 Q20.9,7.2 18.8,7.6 Q15,7.8 14,9.4 Q12.2,8 10.3,9.1Z");
            var ink = inverse ? Green : Forest;
            for (int i = 0; i < 3; i++)
                glyph.Children.Add(new System.Windows.Shapes.Path { Fill = ink, Data = blade, RenderTransform = new RotateTransform(i*120,12,12) });
            glyph.Children.Add(new System.Windows.Shapes.Ellipse { Width = 5, Height = 5, Fill = ink, Margin = new Thickness(9.5,9.5,0,0) });
            return new Border { Background = inverse ? Forest : Green, Child = glyph, Width = 32, Height = 32,
                CornerRadius = new CornerRadius(9), Margin = new Thickness(0,0,10,0) };
        }

        // Only static, embedded markup. No files, URLs or user data are parsed.
        internal static readonly ResourceDictionary Skins = (ResourceDictionary)XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <ControlTemplate x:Key='Button' TargetType='Button'>
  <Border x:Name='face' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'
          CornerRadius='9' Padding='{TemplateBinding Padding}'>
   <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
  </Border>
  <ControlTemplate.Triggers>
   <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='face' Property='BorderBrush' Value='#66847D'/></Trigger>
   <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='face' Property='BorderBrush' Value='#EDF4F1'/></Trigger>
   <Trigger Property='IsPressed' Value='True'><Setter Property='Opacity' Value='.72'/></Trigger>
   <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='.52'/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 <ControlTemplate x:Key='Switch' TargetType='CheckBox'>
  <Border x:Name='face' BorderThickness='1' CornerRadius='12' Background='Transparent'>
   <StackPanel Orientation='Horizontal'>
    <ContentPresenter VerticalAlignment='Center' Margin='0,0,9,0'/>
    <Border x:Name='pill' Width='40' Height='22' Background='#203235' CornerRadius='11'>
     <Ellipse x:Name='thumb' Width='16' Height='16' Fill='#B1C6C1' HorizontalAlignment='Left' Margin='3,0'/>
    </Border>
   </StackPanel>
  </Border>
  <ControlTemplate.Triggers>
   <Trigger Property='IsChecked' Value='True'>
    <Setter TargetName='pill' Property='Background' Value='#C8FA8E'/>
    <Setter TargetName='thumb' Property='HorizontalAlignment' Value='Right'/>
    <Setter TargetName='thumb' Property='Fill' Value='#112B22'/>
   </Trigger>
   <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='thumb' Property='Opacity' Value='.8'/></Trigger>
   <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='face' Property='BorderBrush' Value='#9AD1E8'/></Trigger>
   <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='.5'/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 <ControlTemplate x:Key='Number' TargetType='TextBox'>
  <Border x:Name='field' Background='#0E1719' CornerRadius='12' BorderBrush='#274043' BorderThickness='1' Padding='6,3,9,3'>
   <DockPanel>
    <TextBlock DockPanel.Dock='Right' Text='{TemplateBinding Tag}' Margin='4,0,0,0' Foreground='#89A19E' VerticalAlignment='Center'/>
    <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/>
   </DockPanel>
  </Border>
  <ControlTemplate.Triggers>
   <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='field' Property='BorderBrush' Value='#C8FA8E'/></Trigger>
   <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='.6'/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 <ControlTemplate x:Key='Blank' TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate>
 <ControlTemplate x:Key='Slider' TargetType='Slider'>
  <Grid Background='Transparent'>
   <Border Height='6' CornerRadius='3' Background='#0E1719'/>
   <Track x:Name='PART_Track'>
    <Track.DecreaseRepeatButton>
     <RepeatButton Command='Slider.DecreaseLarge' Background='{TemplateBinding Foreground}' Focusable='False'>
      <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'>
       <Grid Background='Transparent'><Border Height='6' Margin='0,0,-8,0' CornerRadius='3' Background='{TemplateBinding Background}'/></Grid>
      </ControlTemplate></RepeatButton.Template>
     </RepeatButton>
    </Track.DecreaseRepeatButton>
    <Track.Thumb>
     <Thumb Width='16' Height='16' Background='{TemplateBinding Foreground}'>
      <Thumb.Template><ControlTemplate TargetType='Thumb'>
       <Ellipse Fill='#0E1719' Stroke='{TemplateBinding Background}' StrokeThickness='4'/>
      </ControlTemplate></Thumb.Template>
     </Thumb>
    </Track.Thumb>
    <Track.IncreaseRepeatButton><RepeatButton Template='{StaticResource Blank}' Focusable='False' Command='Slider.IncreaseLarge'/></Track.IncreaseRepeatButton>
   </Track>
  </Grid>
  <ControlTemplate.Triggers>
   <Trigger Property='IsKeyboardFocused' Value='True'><Setter Property='Foreground' Value='White'/></Trigger>
   <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='.45'/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 <Style TargetType='ScrollBar'>
  <Setter Property='Width' Value='10'/>
  <Setter Property='Template'><Setter.Value>
   <ControlTemplate TargetType='ScrollBar'>
    <Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='Vertical'>
     <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Template='{StaticResource Blank}'/></Track.DecreaseRepeatButton>
     <Track.Thumb>
      <Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
       <Border x:Name='grip' CornerRadius='3' Background='#2A4145' Width='6'/>
       <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='grip' Property='Background' Value='#3E5D62'/></Trigger>
       </ControlTemplate.Triggers>
      </ControlTemplate></Thumb.Template></Thumb>
     </Track.Thumb>
     <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Template='{StaticResource Blank}'/></Track.IncreaseRepeatButton>
    </Track>
   </ControlTemplate>
  </Setter.Value></Setter>
 </Style>
 <Style TargetType='ToolTip'>
  <Setter Property='Foreground' Value='#EDF4F1'/>
  <Setter Property='Template'><Setter.Value>
   <ControlTemplate TargetType='ToolTip'>
    <Border CornerRadius='9' Background='#141F21' BorderBrush='#2A4145' BorderThickness='1' Padding='11,7'><ContentPresenter/></Border>
   </ControlTemplate>
  </Setter.Value></Setter>
 </Style>
</ResourceDictionary>");
    }

    internal sealed partial class MainWindow
    {
        private static readonly Brush Base = UiTheme.Base, Surface = UiTheme.Surface, Rim = UiTheme.Rim,
            Dim = UiTheme.Dim, Green = UiTheme.Green, Blue = UiTheme.Blue, Ink = UiTheme.Ink, Gold = UiTheme.Gold;

        internal static TextBlock Text(string text, double size, Brush color, bool bold = false)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        }

        internal static Button Btn(string label, Action run, bool accent = false)
        {
            var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(12,4,12,4), MinHeight = 30,
                FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Template = (ControlTemplate)UiTheme.Skins["Button"], Cursor = Cursors.Hand,
                BorderBrush = Brushes.Transparent, Background = accent ? Green : Rim, Foreground = accent ? UiTheme.Forest : Ink };
            b.Click += delegate { run(); };
            return b;
        }

        private static CheckBox Check(string text)
        {
            return new CheckBox { Content = text, FontSize = 12, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center,
                Template = (ControlTemplate)UiTheme.Skins["Switch"], Cursor = Cursors.Hand };
        }

        private static Border Rail(Panel panel, double pad = 10)
        {
            foreach (Button b in panel.Children)
            {
                b.FontSize = 13;
                b.Padding = new Thickness(pad,2,pad,2);
                b.MinHeight = 27;
            }
            return new Border { Child = panel, Background = UiTheme.Well, BorderBrush = UiTheme.Edge,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(3),
                VerticalAlignment = VerticalAlignment.Center };
        }

        private static void Highlight(Panel panel, int index, bool bright = false)
        {
            for (int i = 0; i < panel.Children.Count; i++)
            {
                var b = (Button)panel.Children[i];
                b.Background = index != i ? Brushes.Transparent : bright ? Green : UiTheme.Active;
                b.Foreground = index != i ? Dim : bright ? UiTheme.Forest : Green;
                AutomationProperties.SetItemStatus(b, index == i ? "已选中" : "");
            }
        }

        private static TextBox NumberBox(string name, string unit)
        {
            var box = new TextBox { Width = 68, Height = 29, MaxLength = 3, Tag = unit,
                TextAlignment = TextAlignment.Right, Template = (ControlTemplate)UiTheme.Skins["Number"],
                Foreground = Ink, CaretBrush = Green, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(box, name);
            box.GotKeyboardFocus += delegate { box.SelectAll(); };
            return box;
        }

        private static Slider ScaleFor(TextBox box, int min, int max, Brush ink)
        {
            // Boost has one detent below 5 W: 0 means follow the firmware, never 1..4 W.
            bool boost = min == 0;
            var slider = new Slider { Minimum = boost ? 4 : min, Maximum = max, SmallChange = 1, LargeChange = 1, Height = 24,
                Foreground = ink, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Cursor = Cursors.Hand,
                Template = (ControlTemplate)UiTheme.Skins["Slider"] };
            AutomationProperties.SetName(slider, AutomationProperties.GetName(box));
            bool updating = false;
            box.TextChanged += delegate {
                int value = Parse(box);
                if (boost && value == 0) value = 4;
                if (value < slider.Minimum || value > max) return;
                updating = true;
                slider.Value = value;
                updating = false;
            };
            slider.ValueChanged += delegate {
                if (updating) return;
                box.Text = boost && slider.Value == 4 ? "0" : ((int)slider.Value).ToString();
            };
            box.IsEnabledChanged += delegate { slider.IsEnabled = box.IsEnabled; };
            return slider;
        }

        private static StackPanel Heading(string label, string data, Brush color)
        {
            var row = Row();
            row.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Width = 20, Height = 20,
                Stroke = color, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,8,0) });
            row.Children.Add(Text(label,16,Ink,true));
            return row;
        }

        private static StackPanel Row() { return new StackPanel { Orientation = Orientation.Horizontal }; }
        private static Border Card(UIElement content)
        {
            return new Border { Background = Surface, BorderBrush = Rim, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16), Margin = new Thickness(6), Padding = new Thickness(15,15,15,15), Child = content };
        }
        private static void Place(Grid panel, UIElement child, int row, int column)
        {
            Grid.SetRow(child, row);
            Grid.SetColumn(child, column);
            panel.Children.Add(child);
        }
        internal static DockPanel Pair(UIElement left, UIElement right)
        {
            var pair = new DockPanel();
            DockPanel.SetDock(right, Dock.Right);
            pair.Children.Add(right);
            pair.Children.Add(left);
            return pair;
        }
        internal static Border Pill(UIElement content, Brush fill)
        {
            return new Border { Child = content, CornerRadius = new CornerRadius(12), Background = fill,
                Padding = new Thickness(10,4,10,4), VerticalAlignment = VerticalAlignment.Center };
        }
        private static System.Windows.Shapes.Ellipse Dot(Brush ink)
        {
            return new System.Windows.Shapes.Ellipse { Height = 7, Width = 7, Fill = ink, Margin = new Thickness(0,0,8,0) };
        }
    }
}
