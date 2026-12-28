using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// Right-click menus: real WPF ContextMenus (keyboard, access keys, submenus and InputGestureText work as in any
    /// Windows menu) drawn with the app's Nc.* brushes, rounded like the editor's drop-down menus, in light and dark.
    /// Disabled items are greyed; each item's Tag is a short id the self-test looks for.
    /// </summary>
    internal static class NcMenu
    {
        private const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='Nc.ContextMenu' TargetType='ContextMenu'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='Grid.IsSharedSizeScope' Value='True'/>
    <Setter Property='FontFamily' Value='{DynamicResource UiFont}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Foreground' Value='{DynamicResource Nc.Text}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='{DynamicResource Nc.Panel}' BorderBrush='{DynamicResource Nc.Line}' BorderThickness='1' CornerRadius='8' Padding='4' Margin='0,0,8,8' MinWidth='220'>
            <Border.Effect><DropShadowEffect BlurRadius='10' ShadowDepth='2' Opacity='0.35'/></Border.Effect>
            <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' MaxHeight='600' Focusable='False'>
              <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
            </ScrollViewer>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='{x:Static MenuItem.SeparatorStyleKey}' TargetType='Separator'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Separator'>
          <Rectangle Height='1' Margin='6,4,6,4' Fill='{DynamicResource Nc.Line}'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Nc.Text}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='5' Padding='8,5,8,5' MinHeight='30'>
            <Grid>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width='24'/>
                <ColumnDefinition Width='*'/>
                <ColumnDefinition Width='Auto' SharedSizeGroup='NcMenuGesture'/>
                <ColumnDefinition Width='16'/>
              </Grid.ColumnDefinitions>
              <ContentPresenter x:Name='IconHost' ContentSource='Icon' Width='16' Height='16' HorizontalAlignment='Left' VerticalAlignment='Center'/>
              <ContentPresenter Grid.Column='1' ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center'/>
              <TextBlock x:Name='Gesture' Grid.Column='2' Text='{TemplateBinding InputGestureText}' Margin='24,0,0,0' FontSize='12' VerticalAlignment='Center' Foreground='{DynamicResource Nc.TextMuted}'/>
              <Path x:Name='Arrow' Grid.Column='3' Data='M0,0 L4,4 L0,8' Stroke='{TemplateBinding Foreground}' StrokeThickness='1.5' HorizontalAlignment='Right' VerticalAlignment='Center' Visibility='Collapsed'/>
              <Popup x:Name='PART_Popup' Placement='Right' HorizontalOffset='2' VerticalOffset='-5' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'
                     IsOpen='{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}'>
                <Border Background='{DynamicResource Nc.Panel}' BorderBrush='{DynamicResource Nc.Line}' BorderThickness='1' CornerRadius='8' Padding='4' Margin='0,0,8,8' MinWidth='200'
                        TextElement.Foreground='{DynamicResource Nc.Text}' TextElement.FontFamily='{DynamicResource UiFont}' TextElement.FontSize='13' Grid.IsSharedSizeScope='True'>
                  <Border.Effect><DropShadowEffect BlurRadius='10' ShadowDepth='2' Opacity='0.35'/></Border.Effect>
                  <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' MaxHeight='560' Focusable='False'>
                    <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
                  </ScrollViewer>
                </Border>
              </Popup>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Nc.Raised}'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Nc.AccentSoft}'/>
            </Trigger>
            <Trigger Property='IsSubmenuOpen' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Nc.Raised}'/>
            </Trigger>
            <Trigger Property='HasItems' Value='True'>
              <Setter TargetName='Arrow' Property='Visibility' Value='Visible'/>
              <Setter TargetName='Gesture' Property='Visibility' Value='Collapsed'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter TargetName='Bd' Property='Opacity' Value='0.45'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

        private static ResourceDictionary _resources;

        /// <summary>The menu styles (parsed once; the brushes are dynamic, so a theme switch restyles open menus too).</summary>
        internal static ResourceDictionary Resources => _resources ?? (_resources = (ResourceDictionary)XamlReader.Parse(Xaml));

        /// <summary>A new themed context menu.</summary>
        public static ContextMenu Create(string name)
        {
            var m = new ContextMenu();
            m.Resources.MergedDictionaries.Add(Resources);
            m.Style = (Style)Resources["Nc.ContextMenu"];
            AutomationProperties.SetName(m, name);
            return m;
        }

        /// <summary>Adds an item. <paramref name="gesture"/> is shown on the right (the shortcut that does the same thing).</summary>
        public static MenuItem Item(ItemsControl parent, string id, string header, Action action, string gesture = null, string icon = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, Tag = id, InputGestureText = gesture ?? "", IsEnabled = enabled };
            if (icon != null) mi.Icon = Icons.Make(icon);
            AutomationProperties.SetName(mi, header.Replace("_", ""));
            if (action != null)
                mi.Click += (s, e) =>
                {
                    if (!ReferenceEquals(e.OriginalSource, mi)) return; // a submenu item's click bubbles through its parent
                    e.Handled = true;
                    try { action(); }
                    catch (Exception ex) { Log.Error("Menu item '" + header + "' failed", ex); NcDialog.Error(Window.GetWindow(mi) ?? Application.Current?.MainWindow, "That didn't work", header.Replace("_", ""), ex); }
                };
            parent.Items.Add(mi);
            return mi;
        }

        /// <summary>A submenu.</summary>
        public static MenuItem Sub(ItemsControl parent, string id, string header, string icon = null)
        {
            var mi = Item(parent, id, header, null, null, icon);
            return mi;
        }

        public static void Separator(ItemsControl parent)
        {
            // no separator first, last or twice in a row
            if (parent.Items.Count == 0 || parent.Items[parent.Items.Count - 1] is Separator) return;
            parent.Items.Add(new Separator());
        }

        /// <summary>Removes a trailing separator and hidden runs, then opens the menu at the mouse over <paramref name="target"/>.</summary>
        public static void Show(ContextMenu m, UIElement target)
        {
            Tidy(m);
            m.PlacementTarget = target;
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            m.IsOpen = true;
        }

        /// <summary>Opens the menu below or beside an element (keyboard: Apps key or Shift+F10).</summary>
        public static void ShowAt(ContextMenu m, UIElement target, Rect area)
        {
            Tidy(m);
            m.PlacementTarget = target;
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            m.PlacementRectangle = area;
            m.IsOpen = true;
        }

        private static void Tidy(ItemsControl m)
        {
            while (m.Items.Count > 0 && m.Items[m.Items.Count - 1] is Separator) m.Items.RemoveAt(m.Items.Count - 1);
        }

        /// <summary>The item with that id (searching submenus too), or null.</summary>
        public static MenuItem Find(ItemsControl m, string id)
        {
            foreach (var mi in m.Items.OfType<MenuItem>())
            {
                if (Equals(mi.Tag, id)) return mi;
                var deeper = Find(mi, id);
                if (deeper != null) return deeper;
            }
            return null;
        }

        /// <summary>The ids of the visible items, in order (separators as "-").</summary>
        public static string[] Ids(ItemsControl m) =>
            m.Items.Cast<object>().Where(o => !(o is UIElement u) || u.Visibility == Visibility.Visible)
                .Select(o => o is MenuItem mi ? mi.Tag as string : "-").ToArray();
    }
}
