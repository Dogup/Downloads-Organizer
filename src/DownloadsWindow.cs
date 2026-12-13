using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class RecentItem
{
    internal readonly string Path;
    internal readonly bool IsDirectory;
    internal readonly long Order;
    internal readonly bool Next, Protected;
    internal string Destination { get { return Organizer.Destination(System.IO.Path.GetFileName(Path), IsDirectory); } }

    internal RecentItem(string path, bool isDirectory, long order, bool next = false, bool kept = false)
    {
        Path = path;
        IsDirectory = isDirectory;
        Order = order;
        Next = next;
        Protected = kept;
    }
}

internal sealed class MovedItem
{
    internal readonly string Path;
    internal readonly string FileKey, Source, Stamp;
    internal readonly DateTimeOffset Time;
    internal string Name { get { return System.IO.Path.GetFileName(Path); } }
    internal string Category { get { return System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path)); } }

    internal MovedItem(string path, string fileKey, DateTimeOffset time, string source, string stamp)
    {
        Path = path;
        FileKey = fileKey;
        Source = source;
        Stamp = stamp;
        Time = time;
    }
}

internal sealed partial class DownloadsWindow : Form
{
    private static readonly Color Surface = Color.FromArgb(17, 21, 23);
    private static readonly Color PanelColor = Color.FromArgb(25, 31, 34);
    private static readonly Color Border = Color.FromArgb(52, 64, 68);
    private static readonly Color Ink = Color.FromArgb(238, 243, 242);
    private static readonly Color Muted = Color.FromArgb(164, 180, 182);
    private static readonly Color Accent = Color.FromArgb(108, 242, 208);
    private static readonly Color Warning = Color.FromArgb(255, 198, 110);
    private static readonly Color Selected = Color.FromArgb(38, 62, 58);
    private static readonly Color[] CategoryColors = {
        Color.FromArgb(135, 181, 255), Color.FromArgb(103, 231, 199), Color.FromArgb(213, 167, 255),
        Color.FromArgb(255, 153, 176), Color.FromArgb(255, 197, 110), Color.FromArgb(166, 184, 188),
        Color.FromArgb(176, 226, 133)
    };

    private readonly ListBox list = new ListBox();
    private readonly Label empty = new Label();
    private readonly Label state = new Label();
    private readonly Label columns = new Label();
    private readonly Button latestTab;
    private readonly Button movedTab;
    private readonly Bitmap[] icons;
    private readonly Button[] categoryButtons = new Button[Organizer.Categories.Length];
    private readonly Font detailFont = new Font("Segoe UI", 9F);
    private readonly Font nameFont = new Font("Segoe UI", 10F, FontStyle.Regular);
    private readonly Action<string> open;
    private readonly Action<MovedItem> reveal;
    private RecentItem[] current = new RecentItem[0];
    private MovedItem[] moves = new MovedItem[0];
    private bool showMoves;
    private readonly Action<MovedItem> undo;
    private readonly Action<CatalogEntry[]> sort;
    private readonly Func<string> getRoot;
    private readonly Button waiting;
    private readonly TextBox search = new TextBox();
    private string[] reasons = new string[0];

    internal DownloadsWindow(Func<string> root, Icon icon, Action<string> open, Action<MovedItem> reveal,
        Action<MovedItem> undo, Action<CatalogEntry[]> sort)
    {
        this.undo = undo;
        this.sort = sort;
        getRoot = root;
        this.open = open;
        this.reveal = reveal;
        Text = "Downloads Organizer";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10F);
        ClientSize = new Size(990, 632);
        MinimumSize = SizeFromClientSize(new Size(794, 515));
        BackColor = Surface;
        ForeColor = Ink;
        DoubleBuffered = true;

        var layout = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(28, 20, 28, 15),
            ColumnCount = 1, RowCount = 6, Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 64, 32, 102, 61 })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        Controls.Add(layout);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        header.ColumnCount = 3;
        header.RowCount = 1;
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 218));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 178));
        var title = Caption("Downloads", Ink);
        title.Font = new Font("Segoe UI Semibold", 28F, FontStyle.Regular);
        header.Controls.Add(title, 0, 0);
        var explorer = MakeButton("Open in File Explorer", PanelColor, Ink);
        explorer.Height = 38;
        explorer.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        explorer.Click += (sender, args) => open(root());
        header.Controls.Add(explorer, 2, 0);
        var searchPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            Margin = new Padding(0, 0, 18, 3) };
        searchPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        searchPanel.Controls.Add(Caption("Name or extension", Muted),0,0);
        search.AccessibleName = "Name or extension";
        search.BackColor = PanelColor;
        search.ForeColor = Ink;
        search.BorderStyle = BorderStyle.FixedSingle;
        search.Dock = DockStyle.Fill;
        search.Margin = Padding.Empty;
        search.TextChanged += (s,e) => RebuildRows();
        searchPanel.Controls.Add(search,0,1);
        header.Controls.Add(searchPanel, 1, 0);
        layout.Controls.Add(header, 0, 0);

        var categoryTitle = Caption("Category folders", Muted);
        layout.Controls.Add(categoryTitle, 0, 1);
        var categories = new TableLayoutPanel {
            Dock = DockStyle.Fill, ColumnCount = Organizer.Categories.Length, RowCount = 1, Margin = Padding.Empty
        };
        categories.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        icons = new Bitmap[Organizer.Categories.Length];
        for (int i = 0; i < Organizer.Categories.Length; i++)
        {
            string name = Organizer.Categories[i];
            categories.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / icons.Length));
            var button = MakeButton(name + "\r\nMeasuring…", PanelColor, Ink);
            categoryButtons[i] = button;
            button.Dock = DockStyle.Fill;
            button.Margin = new Padding(0, 0, i == icons.Length - 1 ? 0 : 8, 0);
            button.TextImageRelation = TextImageRelation.ImageAboveText;
            button.Image = icons[i] = CategoryIcon(i);
            button.Click += (sender, args) => open(Path.Combine(root(), name));
            categories.Controls.Add(button, i, 0);
        }
        layout.Controls.Add(categories, 0, 2);

        var tabs = new FlowLayoutPanel {
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 15, 0, 0), WrapContents = false
        };
        latestTab = MakeButton("Latest 5", PanelColor, Muted);
        movedTab = MakeButton("Recent moves", PanelColor, Muted);
        waiting = MakeButton("Pending", PanelColor, Muted);
        var browse = MakeButton("Browse by type", PanelColor, Ink);
        var organize = MakeButton("Sort Other", PanelColor, Ink);
        waiting.Click += (sender,args) => ShowWaiting();
        browse.Click += (sender,args) => Browse(false);
        organize.Click += (sender,args) => Browse(true);
        foreach (Button tab in new[] { latestTab, movedTab, waiting, browse, organize })
        {
            tab.Size = new Size(135, 35);
            tab.Margin = new Padding(0, 0, 8, 0);
            tabs.Controls.Add(tab);
        }
        latestTab.Click += (sender, args) => ShowList(false);
        movedTab.Click += (sender, args) => ShowList(true);
        layout.Controls.Add(tabs, 0, 3);

        var frame = new TableLayoutPanel {
            Dock = DockStyle.Fill, BackColor = Border, ColumnCount = 1, RowCount = 2,
            Padding = new Padding(1), Margin = Padding.Empty
        };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        columns.Dock = DockStyle.Fill;
        columns.Margin = new Padding(0, 0, 0, 1);
        columns.BackColor = PanelColor;
        columns.ForeColor = Muted;
        columns.Paint += PaintColumns;
        frame.Controls.Add(columns, 0, 0);

        var content = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, Margin = Padding.Empty };
        list.Dock = DockStyle.Fill;
        list.BorderStyle = BorderStyle.None;
        list.BackColor = PanelColor;
        list.ForeColor = Ink;
        list.DrawMode = DrawMode.OwnerDrawFixed;
        list.ItemHeight = 42;
        list.IntegralHeight = false;
        list.DrawItem += PaintItem;
        list.AccessibleName = "Latest 5";
        list.MouseClick += (sender, args) =>
        {
            int index = list.IndexFromPoint(args.Location);
            if (showMoves && args.Button == MouseButtons.Left && index >= 0)
            {
                list.SelectedIndex = index;
                if (args.X >= UndoLeft) UndoSelection();
                else ActivateSelection();
            }
        };
        list.MouseDoubleClick += (sender, args) =>
        {
            if (!showMoves && args.Button == MouseButtons.Left && list.IndexFromPoint(args.Location) >= 0)
                ActivateSelection();
        };
        list.KeyDown += (sender, args) =>
        {
            if (args.Control && args.KeyCode == Keys.Z && showMoves)
            {
                args.SuppressKeyPress = true;
                UndoSelection();
            }
            else if (args.KeyCode == Keys.Enter)
            {
                args.SuppressKeyPress = true;
                ActivateSelection();
            }
        };
        content.Controls.Add(list);
        empty.Dock = DockStyle.Fill;
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.ForeColor = Muted;
        content.Controls.Add(empty);
        frame.Controls.Add(content, 0, 1);
        layout.Controls.Add(frame, 0, 4);

        state.Dock = DockStyle.Fill;
        state.TextAlign = ContentAlignment.BottomLeft;
        state.AutoEllipsis = true;
        layout.Controls.Add(state, 0, 5);
        UpdateStatus("Checking Downloads…", 0);
        ShowList(false);
    }

    private int UndoLeft { get { return columns.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - (int)(92 * DeviceDpi / 96F); } }

    private void UndoSelection()
    {
        var selected = list.SelectedItem as Row;
        if (selected == null || selected.Move == null) return;
        MovedItem entry = selected.Move;
        bool inRoot = Routes.Same(getRoot(),Path.GetDirectoryName(entry.Source));
        var next = current.FirstOrDefault(item => item.Next);
        string text = entry.Path + "\r\n\r\nRestore to\r\n" + entry.Source;
        if (inRoot)
        {
            text += "\r\n\r\nThis item will stay in Downloads for 15 minutes.";
            if (next != null) text += "\r\nNext in line to move: " + Path.GetFileName(next.Path)
                + " → " + next.Destination;
        }
        if (MessageBox.Show(this,text + "\r\n\r\nUndo this move?", "Undo move",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            undo(entry);
    }

    private static Label Caption(string text, Color color)
    {
        return new Label { Text = text, ForeColor = color, Dock = DockStyle.Fill, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft };
    }

    private static Button MakeButton(string text, Color background, Color foreground)
    {
        var button = new Button {
            Text = text, BackColor = background, ForeColor = foreground, Margin = Padding.Empty,
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.MouseOverBackColor = Selected;
        button.FlatAppearance.MouseDownBackColor = Surface;
        return button;
    }

    private static Bitmap CategoryIcon(int index)
    {
        var image = new Bitmap(40, 40);
        using (Graphics g = Graphics.FromImage(image))
        using (var pen = new Pen(CategoryColors[index], 1.7F) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawPolygon(pen, new[] { new Point(4, 32), new Point(4, 10), new Point(14, 10),
                new Point(18, 14), new Point(36, 14), new Point(36, 32) });
            switch (index)
            {
                case 0:
                    g.DrawLine(pen, 14, 21, 26, 21);
                    g.DrawLine(pen, 14, 25, 24, 25);
                    break;
                case 1:
                    g.DrawLines(pen, new[] { new Point(12, 26), new Point(17, 21), new Point(21, 25), new Point(24, 22), new Point(28, 26) });
                    break;
                case 2:
                    g.DrawLines(pen, new[] { new Point(12, 23), new Point(16, 23), new Point(19, 19),
                        new Point(22, 27), new Point(25, 23), new Point(28, 23) });
                    break;
                case 3:
                    g.DrawPolygon(pen, new[] { new Point(17, 19), new Point(25, 23), new Point(17, 27) });
                    break;
                case 4:
                    g.DrawLine(pen, 20, 17, 20, 24);
                    g.DrawRectangle(pen, 18, 24, 4, 3);
                    break;
                case 5:
                    for (int x = 14; x <= 26; x += 6) g.DrawEllipse(pen, x, 23, 1, 1);
                    break;
                case 6:
                    g.DrawRectangle(pen, 14, 20, 12, 7);
                    g.DrawLine(pen, 17, 17, 28, 17);
                    break;
            }
        }
        return image;
    }

    private void ShowList(bool moved)
    {
        showMoves = moved;
        search.Clear();
        StyleTab(latestTab, !moved);
        StyleTab(movedTab, moved);
        list.AccessibleName = moved ? "Recent moves" : "Latest 5";
        empty.Text = moved ? "No files have been moved yet." : "No downloads to show.";
        columns.Invalidate();
        RebuildRows();
    }

    private static void StyleTab(Button button, bool active)
    {
        button.ForeColor = active ? Accent : Muted;
        button.BackColor = active ? Selected : PanelColor;
        button.FlatAppearance.BorderColor = active ? Accent : Border;
    }

    internal void UpdateItems(RecentItem[] items, MovedItem[] history, string[] pending)
    {
        reasons = pending;
        waiting.Text = "Pending  " + pending.Length;
        waiting.ForeColor = pending.Length == 0 ? Muted : Warning;
        if (waitingList != null && !waitingList.IsDisposed) FillWaiting();
        bool changed = showMoves ? !ReferenceEquals(moves, history) :
            items.Length != current.Length || !items.Zip(current, (a, b) =>
                a.Path == b.Path && a.Order == b.Order && a.IsDirectory == b.IsDirectory && a.Next == b.Next && a.Protected == b.Protected).All(equal => equal);
        current = items;
        moves = history;
        if (changed) RebuildRows();
    }

    internal void UpdateCategorySize(int index, string size)
    {
        string caption = Organizer.Categories[index] + "\r\n" + size;
        if (categoryButtons[index].Text != caption) categoryButtons[index].Text = caption;
    }
    internal void UpdateStatus(string message, int severity)
    {
        state.Text = message;
        state.ForeColor = severity == 2 ? Warning : severity == 1 ? Muted : Accent;
    }

    private void RebuildRows()
    {
        var selected = list.SelectedItem as Row;
        int top = list.Items.Count == 0 ? 0 : list.TopIndex;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            string term = search.Text.Trim();
            empty.Text = term.Length > 0 ? "No matching items." : showMoves ? "No files have been moved yet." : "No downloads to show.";
            if (showMoves)
            {
                foreach (MovedItem move in moves.Where(m => m.Name.IndexOf(term,StringComparison.CurrentCultureIgnoreCase) >= 0))
                    list.Items.Add(new Row(move.Path, move.Category, move.Time.LocalDateTime, move));
            }
            else
            {
                foreach (RecentItem item in current.Where(i => Path.GetFileName(i.Path).IndexOf(term,StringComparison.CurrentCultureIgnoreCase) >= 0))
                    list.Items.Add(new Row(item.Path, (item.Protected ? "Protected" : item.Next ? "Next → " : "") +
                        (item.Protected ? "" : item.Destination.Replace("Other\\","")) ,
                        new DateTime(item.Order, DateTimeKind.Utc).ToLocalTime(), null));
            }
            for (int i = 0; selected != null && i < list.Items.Count; i++)
            {
                if (((Row)list.Items[i]).Path == selected.Path) { list.SelectedIndex = i; break; }
            }
            if (list.Items.Count > 0) list.TopIndex = Math.Min(top, list.Items.Count - 1);
            bool hasRows = list.Items.Count > 0;
            empty.Visible = !hasRows;
            list.Visible = hasRows;
        }
        finally { list.EndUpdate(); }
    }

    private void ActivateSelection()
    {
        var row = list.SelectedItem as Row;
        if (row == null) return;
        if (row.Move == null) open(row.Path);
        else reveal(row.Move);
    }

    private void PaintColumns(object sender, PaintEventArgs args)
    {
        DrawCells(args.Graphics, columns.ClientRectangle, "Name", showMoves ? "Category" : "Destination",
            showMoves ? "Moved" : "Added", Muted, false);
    }

    private void PaintItem(object sender, DrawItemEventArgs args)
    {
        if (args.Index < 0) return;
        var row = (Row)list.Items[args.Index];
        bool selected = (args.State & DrawItemState.Selected) != 0;
        using (var brush = new SolidBrush(selected ? Selected : PanelColor))
            args.Graphics.FillRectangle(brush, args.Bounds);
        using (var pen = new Pen(selected ? Accent : Border))
        {
            args.Graphics.DrawLine(pen, args.Bounds.Left, args.Bounds.Bottom - 1, args.Bounds.Right, args.Bounds.Bottom - 1);
        }
        DrawCells(args.Graphics, args.Bounds, Path.GetFileName(row.Path), row.Type.Length == 0 ? "File" : row.Type,
            row.Date.ToString("yyyy-MM-dd  HH:mm", System.Globalization.CultureInfo.InvariantCulture), selected ? Accent : Ink, true);
        if (row.Move != null)
        {
            TextRenderer.DrawText(args.Graphics,"Undo",detailFont,
                new Rectangle(UndoLeft,args.Bounds.Top,args.Bounds.Right-UndoLeft,args.Bounds.Height),
                Accent, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
        }
        args.DrawFocusRectangle();
    }

    private void DrawCells(Graphics graphics, Rectangle bounds, string name, string type, string date, Color primary, bool row)
    {
        float scale = graphics.DpiX / 96F;
        int inset = (int)(15 * scale);
        int dateWidth = (int)(162 * scale);
        int typeWidth = (int)((showMoves ? 170 : 242) * scale);
        int right = showMoves ? UndoLeft : bounds.Left + columns.ClientSize.Width - inset - SystemInformation.VerticalScrollBarWidth;
        int nameWidth = Math.Max(1, right - dateWidth - typeWidth - bounds.Left - inset);
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(graphics, name, row ? nameFont : detailFont,
            new Rectangle(bounds.Left + inset, bounds.Top, nameWidth - Math.Min(4, nameWidth - 1), bounds.Height), primary, flags);
        TextRenderer.DrawText(graphics, type, detailFont, new Rectangle(right - dateWidth - typeWidth, bounds.Top, typeWidth, bounds.Height), type.StartsWith("Next") ? Accent : type == "Protected" ? Warning : Muted, flags);
        TextRenderer.DrawText(graphics, date, detailFont, new Rectangle(right - dateWidth, bounds.Top, dateWidth, bounds.Height), Muted, flags);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        list.ItemHeight = (int)Math.Round(42 * (double)DeviceDpi / 96);
    }

    internal void ShowFromTray(bool transfers = false)
    {
        if (transfers) ShowList(true);
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (Bitmap image in icons) if (image != null) image.Dispose();
            nameFont.Dispose();
            detailFont.Dispose();
        }
    }

    private sealed class Row
    {
        internal readonly string Path, Type;
        internal readonly DateTime Date;
        internal readonly MovedItem Move;

        internal Row(string path, string type, DateTime date, MovedItem move)
        {
            Path = path;
            Type = type;
            Date = date;
            Move = move;
        }

        public override string ToString() { return System.IO.Path.GetFileName(Path); }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
