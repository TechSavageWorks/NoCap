using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Themes;

namespace NoCap.Library
{
    /// <summary>One row of the thumbnail grid. The grid is a virtualised list of rows, so only visible rows exist.</summary>
    internal sealed class LibraryRow
    {
        public LibraryItem[] Items;
        public int Index;
        public string GroupKey, Heading;
        public int GroupCount;
        public bool Collapsed;
        public int Start;
    }

    /// <summary>A row's visual: reuses its tiles when the list recycles it for another row.</summary>
    internal sealed class LibraryRowView : StackPanel
    {
        private readonly List<LibraryTile> _tiles = new List<LibraryTile>();
        private readonly StackPanel _cards = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly TextBlock _heading = new TextBlock
        {
            FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        internal Button GroupButton { get; } = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 12, 6, 4),
            MinHeight = 30, Padding = new Thickness(10, 0, 10, 0), Visibility = Visibility.Collapsed,
        };
        private LibraryWindow _owner;

        public LibraryRowView()
        {
            Margin = new Thickness(8, 0, 8, 0);
            _heading.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            GroupButton.Content = _heading;
            AutomationProperties.SetAutomationId(GroupButton, "LibraryGroupHeader");
            GroupButton.Click += (s, e) => _owner?.ToggleGroup(DataContext as LibraryRow, GroupButton.IsKeyboardFocusWithin);
            Children.Add(GroupButton);
            Children.Add(_cards);
            DataContextChanged += (s, e) => Bind(e.NewValue as LibraryRow);
            Loaded += (s, e) => Bind(DataContext as LibraryRow);
        }

        private void Bind(LibraryRow row)
        {
            _owner = _owner ?? Window.GetWindow(this) as LibraryWindow ?? LibraryWindow.Instance;
            if (_owner == null) return;
            bool hasHeading = row?.Heading != null;
            GroupButton.Visibility = hasHeading ? Visibility.Visible : Visibility.Collapsed;
            _heading.Text = hasHeading ? (row.Collapsed ? "▸  " : "▾  ") + row.Heading + "  (" + row.GroupCount.ToString("N0") + ")" : "";
            string action = hasHeading ? (row.Collapsed ? "Expand " : "Collapse ") + row.Heading + " (" + row.GroupCount.ToString("N0") + ")" : "";
            GroupButton.ToolTip = hasHeading ? action : null;
            AutomationProperties.SetName(GroupButton, action);
            int n = row?.Items?.Length ?? 0;
            while (_tiles.Count < n)
            {
                var t = new LibraryTile(_owner);
                _tiles.Add(t);
                _cards.Children.Add(t);
            }
            for (int i = 0; i < _tiles.Count; i++)
            {
                if (i < n) { _tiles[i].Visibility = Visibility.Visible; _tiles[i].Bind(row.Items[i]); }
                else { _tiles[i].Visibility = Visibility.Collapsed; _tiles[i].Bind(null); }
            }
        }
    }

    /// <summary>A thumbnail with its name. Click selects (Ctrl adds, Shift extends), double-click opens, drag copies the files out.</summary>
    internal sealed class LibraryTile : Border
    {
        private readonly LibraryWindow _owner;
        private readonly Image _image = new Image { Stretch = Stretch.Uniform };
        private readonly TextBlock _name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
        private readonly TextBlock _meta = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 };
        private readonly TextBlock _star = new TextBlock { Text = "★", FontSize = 15 };
        private readonly Border _starHost; // the click target for the star: bigger than the glyph, never starts a drag
        private readonly TextBlock _badge = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Padding = new Thickness(5, 1, 5, 1) };
        private readonly Border _badgeHost;
        internal Button DeleteButton { get; }
        private Point? _pressAt;
        private bool _hover;
        private bool _selectOnRelease, _copyOnRelease;

        public LibraryItem Item { get; private set; }

        public LibraryTile(LibraryWindow owner)
        {
            _owner = owner;
            owner.RegisterTile(this);
            CornerRadius = new CornerRadius(8);
            BorderThickness = new Thickness(2);
            Margin = new Thickness(6);
            Padding = new Thickness(6);
            Cursor = Cursors.Hand;
            SnapsToDevicePixels = true;
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
            _name.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            _meta.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            _starHost = new Border
            {
                Child = _star, Padding = new Thickness(5, 1, 5, 2), Margin = new Thickness(0, 3, 3, 0), CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Arrow,
            };
            System.Windows.Automation.AutomationProperties.SetName(_starHost, "Favourite");
            _starHost.MouseEnter += (s, e) => UpdateStar();
            _starHost.MouseLeave += (s, e) => UpdateStar();
            _starHost.MouseLeftButtonDown += (s, e) =>
            {
                // the star alone: no select, no drag; it marks just this capture
                e.Handled = true;
                if (Item != null) _owner.SetFavourite(new[] { Item }, !Item.Favourite);
            };
            _starHost.MouseLeftButtonUp += (s, e) => e.Handled = true;
            _badge.SetResourceReference(TextBlock.ForegroundProperty, "Nc.OnAccent");
            _badgeHost = new Border { Child = _badge, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6) };
            _badgeHost.SetResourceReference(Border.BackgroundProperty, "Nc.Accent");

            var picture = new Grid();
            var frame = new Border { CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = _image };
            frame.SetResourceReference(Border.BackgroundProperty, "Nc.Canvas");
            picture.Children.Add(frame);
            picture.Children.Add(_starHost);
            picture.Children.Add(_badgeHost);
            DeleteButton = CaptureFiles.MakeDeleteButton(() => { if (Item != null) _owner.DeleteTile(Item); });
            picture.Children.Add(DeleteButton);
            var stack = new DockPanel();
            var text = new StackPanel { Margin = new Thickness(2, 6, 2, 0) };
            text.Children.Add(_name);
            text.Children.Add(_meta);
            DockPanel.SetDock(text, Dock.Bottom);
            stack.Children.Add(text);
            stack.Children.Add(picture);
            Child = stack;
            ApplySize();

            MouseEnter += (s, e) => { _hover = true; UpdateLook(); };
            MouseLeave += (s, e) => { _hover = false; UpdateLook(); if (!IsMouseCaptured) _pressAt = null; };
            MouseLeftButtonDown += OnDown;
            MouseRightButtonUp += (s, e) => { if (Item == null) return; _owner.FocusGrid(); _owner.ShowTileMenu(this); e.Handled = true; };
            MouseMove += OnMove;
            MouseLeftButtonUp += (s, e) =>
            {
                // a plain click on an already selected tile narrows the selection to it, unless it started a drag
                if (_pressAt != null && _selectOnRelease && Item != null) _owner.Select(Item, false, false);
                var copy = _pressAt != null && _copyOnRelease ? Item : null;
                _pressAt = null; _selectOnRelease = false; _copyOnRelease = false;
                if (IsMouseCaptured) ReleaseMouseCapture();
                if (copy != null) _owner.CopyPickedImage(copy);
            };
            LostMouseCapture += (s, e) => { if (!CaptureFiles.IsDragging) _pressAt = null; _owner.TileReleased(); };
        }

        public void ApplySize()
        {
            double w = _owner.TileWidth;
            Width = w + 16;
            ((FrameworkElement)_image.Parent).Height = Math.Round(w * 0.62);
        }

        public void Bind(LibraryItem item)
        {
            Item = item;
            if (item == null) { _image.Source = null; return; }
            if (Math.Abs(Width - (_owner.TileWidth + 16)) > 0.5) ApplySize();
            CaptureFiles.NameDeleteButton(DeleteButton, item.Name);
            _name.Text = item.Name;
            _meta.Text = item.Time.ToString("g") + (string.IsNullOrEmpty(item.App) ? "" : " · " + item.App);
            ToolTip = item.Name + (string.IsNullOrEmpty(item.WindowTitle) ? "" : "\n" + item.WindowTitle);
            UpdateStar();
            string badge = item.Kind == LibraryKind.Video ? "VIDEO" : item.Kind == LibraryKind.Gif ? "GIF" : item.Kind == LibraryKind.Project ? "PROJECT" : null;
            _badge.Text = badge ?? "";
            _badgeHost.Visibility = badge == null ? Visibility.Collapsed : Visibility.Visible;
            UpdateLook();
            var cached = _owner.Thumbs.FromMemory(item);
            if (cached != null) { _image.Source = cached; return; }
            _image.Source = _owner.PlaceholderFor(item.Kind);
            var wanted = item;
            _owner.Thumbs.Request(item, () => ReferenceEquals(Item, wanted) && _owner.IsOpen, bmp =>
            {
                if (ReferenceEquals(Item, wanted) && bmp != null) _image.Source = bmp;
            });
        }

        public void UpdateLook()
        {
            bool selected = Item != null && _owner.IsSelected(Item);
            SetResourceReference(BackgroundProperty, selected ? "Nc.AccentSoft" : _hover ? "Nc.Hover" : "Nc.Panel");
            SetResourceReference(BorderBrushProperty, selected ? "Nc.AccentText" : "Nc.Line");
            // a selected tile keeps a thick accent frame whatever the pointer does (hover only tints others)
            BorderThickness = new Thickness(selected ? 5 : 2);
            Padding = new Thickness(selected ? 3 : 6);
            UpdateStar();
        }

        /// <summary>
        /// A favourite shows a filled star. Any other tile shows an outline star while the pointer is over it (or it's
        /// selected), so one click marks it; the star under the pointer gets a soft background.
        /// </summary>
        private void UpdateStar()
        {
            if (Item == null) { _starHost.Visibility = Visibility.Collapsed; return; }
            bool fav = Item.Favourite, over = _starHost.IsMouseOver;
            bool show = fav || _hover || over || _owner.IsSelected(Item);
            _starHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _star.Text = fav ? "★" : "☆";
            _star.SetResourceReference(TextBlock.ForegroundProperty, fav ? "Nc.Warning" : "Nc.Text");
            _starHost.SetResourceReference(Border.BackgroundProperty, over ? "Nc.Hover" : "Nc.Panel");
            _starHost.ToolTip = fav ? "Remove from favourites" : "Add to favourites";
            System.Windows.Automation.AutomationProperties.SetItemStatus(_starHost, fav ? "Favourite" : "");
        }

        /// <summary>The star's click target (the self-test clicks it).</summary>
        internal FrameworkElement StarButton => _starHost;
        internal bool StarShown => _starHost.Visibility == Visibility.Visible;


        internal static bool OpensOnPress(int clickCount, ModifierKeys mods) =>
            clickCount == 2 && (mods & (ModifierKeys.Control | ModifierKeys.Shift)) == 0;

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (Item == null) return;
            var mods = CaptureFiles.HeldModifiers(); // sample before changing focus
            bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0;
            _owner.FocusGrid();
            // A fast modified click is still a selection gesture, even when WPF reports click count 2.
            if (OpensOnPress(e.ClickCount, mods)) { _owner.Select(Item, false, false); _owner.OpenSelected(); e.Handled = true; return; }
            _copyOnRelease = !ctrl && !shift;
            _selectOnRelease = _owner.IsSelected(Item) && !ctrl && !shift;
            if (!_selectOnRelease) _owner.Select(Item, ctrl, shift);
            _pressAt = e.GetPosition(this);
            // keep the moves coming even when the pointer leaves the tile fast, or the list scrolls it a little
            // when it takes focus; v0.1.10 lost the press on MouseLeave and the drag never started
            _owner.TilePressed();
            CaptureMouse();
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_pressAt == null || e.LeftButton != MouseButtonState.Pressed || Item == null) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _pressAt.Value.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _pressAt.Value.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _pressAt = null; _selectOnRelease = false;
            try { _owner.DragOut(this); }
            finally { _owner.TileReleased(); }
        }
    }
}
