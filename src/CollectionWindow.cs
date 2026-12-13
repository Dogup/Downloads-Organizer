using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Collections.Generic;

internal sealed partial class DownloadsWindow
{
    private ListBox waitingList;

    private Form Dialog(string title)
    {
        return new Form {
            Text = title, Icon = Icon, StartPosition = FormStartPosition.CenterParent,
            BackColor = Surface, ForeColor = Ink, Font = Font, MinimizeBox = false,
            AutoScaleDimensions = new SizeF(96,96), AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(820,460), MinimumSize = new Size(720,350), Padding = new Padding(18)
        };
    }

    private void FillWaiting()
    {
        waitingList.BeginUpdate();
        try
        {
            waitingList.Items.Clear();
            if (reasons.Length == 0) waitingList.Items.Add("No items are waiting.");
            else waitingList.Items.AddRange(reasons);
        }
        finally { waitingList.EndUpdate(); }
    }

    private void ShowWaiting()
    {
        using (var dialog = Dialog("Pending items"))
        {
            waitingList = new ListBox { BackColor = PanelColor, ForeColor = Ink, Dock = DockStyle.Fill,
                IntegralHeight = false, BorderStyle = BorderStyle.None, HorizontalScrollbar = true };
            dialog.Controls.Add(waitingList);
            FillWaiting();
            try { dialog.ShowDialog(this); }
            finally { waitingList = null; }
        }
    }

    private static ComboBox Combo(string title)
    {
        return new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat, AccessibleName = title, BackColor = PanelColor, ForeColor = Ink };
    }

    private void Browse(bool preview)
    {
        using (var dialog = Dialog(preview ? "Sort existing files in Other" : "Browse folders"))
        {
            var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,46));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            dialog.Controls.Add(layout);
            var filters = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,135));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,116));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            var category = Combo("Category");
            category.Items.AddRange(Organizer.Categories);
            category.SelectedItem = preview ? Routes.Other : Organizer.Categories[0];
            category.Enabled = !preview;
            var types = Combo("File type");
            var query = new TextBox { Dock = DockStyle.Fill, AccessibleName = "Search by name", ForeColor = Ink,
                BackColor = PanelColor, BorderStyle = BorderStyle.FixedSingle };
            filters.Controls.Add(category,0,0);
            filters.Controls.Add(types,1,0);
            filters.Controls.Add(Caption("     File name",Muted),2,0);
            filters.Controls.Add(query,3,0);
            layout.Controls.Add(filters,0,0);

            var note = Caption("",Muted);
            layout.Controls.Add(note,0,1);
            var rows = new ListView { View = View.Details, CheckBoxes = preview, FullRowSelect = true,
                MultiSelect = false, Dock = DockStyle.Fill, BackColor = PanelColor, ForeColor = Ink,
                BorderStyle = BorderStyle.None, HideSelection = false, ShowItemToolTips = true };
            rows.Columns.Add(preview ? "File in Other" : "Name",380);
            rows.Columns.Add(preview ? "Destination in Other" : "Location",300);
            rows.Resize += (s,e) =>
            {
                int usable = Math.Max(100,rows.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 5);
                rows.Columns[0].Width = usable / 2;
                rows.Columns[1].Width = usable - rows.Columns[0].Width;
            };
            layout.Controls.Add(rows,0,2);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,154));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,182));
            var count = Caption("",Muted);
            var toggle = MakeButton(preview ? "Select visible" : "Refresh",PanelColor,Ink);
            var action = MakeButton(preview ? "Move selected" : "Show in Explorer",Selected,Accent);
            toggle.Dock = action.Dock = DockStyle.Fill;
            action.Margin = new Padding(8,0,0,0);
            footer.Controls.Add(count,0,0);
            footer.Controls.Add(toggle,1,0);
            footer.Controls.Add(action,2,0);
            layout.Controls.Add(footer,0,3);
            string root = getRoot();
            var files = new List<CatalogEntry>();
            CancellationTokenSource loading = null;
            Action filter = () =>
            {
                string wanted = types.SelectedIndex > 0 ? (string)types.SelectedItem : null;
                string text = query.Text.Trim();
                rows.BeginUpdate();
                try
                {
                    rows.Items.Clear();
                    foreach (var entry in files)
                    {
                        if ((wanted != null && entry.Type != wanted) ||
                            entry.Name.IndexOf(text,StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                        string target = preview ? entry.Target : Path.GetDirectoryName(entry.Path).Substring(root.Length+1);
                        var row = new ListViewItem(new[] {entry.Name,target}) { Tag = entry, ToolTipText = entry.Path };
                        rows.Items.Add(row);
                    }
                    count.Text = rows.Items.Count + (rows.Items.Count == 1 ? " item" : " items");
                }
                finally { rows.EndUpdate(); }
            };
            Action reload = async () =>
            {
                if (loading != null) loading.Cancel();
                using (var job = new CancellationTokenSource())
                {
                    loading = job;
                    string selected = (string)category.SelectedItem;
                    note.Text = "Reading folder…";
                    files.Clear();
                    rows.Items.Clear();
                    types.Items.Clear();
                    count.Text = "";
                    try
                    {
                        var result = await Task.Run(() => Catalog.Read(root,selected,job.Token));
                        if (job.IsCancellationRequested || dialog.IsDisposed) return;
                        if (preview) result.RemoveAll(entry => entry.Key == null);
                        files = result;
                        note.Text = preview ? "Only checked files will move. Changing the filter clears your selection." :
                            "Double-click an item to show it in File Explorer.";
                        types.Items.Add("All types");
                        types.Items.AddRange(files.Select(f => f.Type).Distinct().OrderBy(t=>t).ToArray());
                        types.SelectedIndex = 0;
                    }
                    catch (Exception error)
                    {
                        if (!job.IsCancellationRequested && !dialog.IsDisposed) note.Text = "Could not load the list. " + error.Message;
                    }
                    finally { if (loading == job) loading = null; }
                }
            };
            query.TextChanged += (s,e) => filter();
            types.SelectedIndexChanged += (s,e) => filter();
            category.SelectedIndexChanged += (s,e) => reload();
            dialog.Shown += (s,e) => reload();
            dialog.FormClosed += (s,e) => { if (loading != null) loading.Cancel(); };
            toggle.Click += (s,e) =>
            {
                if (!preview) { reload(); return; }
                bool check = rows.CheckedItems.Count != rows.Items.Count;
                foreach (ListViewItem item in rows.Items) item.Checked = check;
            };
            CatalogEntry[] chosen = null;
            action.Click += (s,e) =>
            {
                if (!Routes.Same(root,getRoot())) { note.Text = "The Downloads location changed. Reopen this window."; return; }
                if (!preview)
                {
                    if (rows.SelectedItems.Count == 0) { note.Text = "Select an item first."; return; }
                    try { WindowsFiles.Reveal(((CatalogEntry)rows.SelectedItems[0].Tag).Path); }
                    catch (Exception error) { note.Text = error.Message; }
                    return;
                }
                var selected = rows.CheckedItems.Cast<ListViewItem>().Select(row => (CatalogEntry)row.Tag).ToArray();
                if (selected.Length == 0) { note.Text = "Check the files you want to move first."; return; }
                if (MessageBox.Show(dialog, selected.Length + " selected. Moving these files may break links in other apps. " +
                    "Only the last 10 moves can be undone individually.\r\n\r\nMove the selected files?", "Other", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                chosen = selected;
                dialog.Close();
            };
            if (!preview) rows.ItemActivate += (s,e) => action.PerformClick();
            dialog.ShowDialog(this);
            if (chosen != null) sort(chosen);
        }
    }
}
