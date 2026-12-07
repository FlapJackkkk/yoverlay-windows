using System.Drawing.Drawing2D;

namespace YOverlay;

// One per monitor, showing a frozen screenshot of that monitor taken just before.
// Drag to pick an area, click for the whole monitor, Esc to cancel. Because the picture
// is captured first, nothing the front app does can cancel or blank the selection.
sealed class SnipForm : Form
{
    readonly Bitmap shot;
    readonly Rectangle screen;
    readonly Point virtualOrigin;
    readonly Action<Bitmap?> done;
    Point? start;
    Point current;
    bool finished;

    public SnipForm(Bitmap shot, Rectangle screen, Point virtualOrigin, Action<Bitmap?> done)
    {
        this.shot = shot;
        this.screen = screen;
        this.virtualOrigin = virtualOrigin;
        this.done = done;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = screen;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        BackColor = Color.Black;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = screen;
    }

    Rectangle Selection
    {
        get
        {
            if (start is not Point s) return Rectangle.Empty;
            return Rectangle.FromLTRB(Math.Min(s.X, current.X), Math.Min(s.Y, current.Y), Math.Max(s.X, current.X), Math.Max(s.Y, current.Y));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var source = new Rectangle(screen.X - virtualOrigin.X, screen.Y - virtualOrigin.Y, screen.Width, screen.Height);
        g.DrawImage(shot, ClientRectangle, source, GraphicsUnit.Pixel);

        var selection = Selection;
        using (var dim = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
        using (var region = new Region(ClientRectangle))
        {
            if (selection.Width > 0 && selection.Height > 0) region.Exclude(selection);
            g.FillRegion(dim, region);
        }
        if (selection.Width > 0 && selection.Height > 0)
        {
            using var pen = new Pen(Color.White, 1);
            g.DrawRectangle(pen, selection);
            Label(g, $"{selection.Width} × {selection.Height}", new Point(selection.Left, Math.Max(0, selection.Top - 26)));
        }
        Label(g, "Drag to capture an area  ·  Click for the whole screen  ·  Esc to cancel", new Point(ClientSize.Width / 2 - 260, 40));
    }

    void Label(Graphics g, string text, Point at)
    {
        using var font = new Font("Segoe UI", 10f, FontStyle.Bold);
        var size = g.MeasureString(text, font);
        var box = new RectangleF(at.X, at.Y, size.Width + 16, size.Height + 8);
        using var back = new SolidBrush(Color.FromArgb(190, 0, 0, 0));
        using var path = new GraphicsPath();
        path.AddRectangle(box);
        g.FillPath(back, path);
        g.DrawString(text, font, Brushes.White, box.X + 8, box.Y + 4);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        start = e.Location;
        current = e.Location;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (start == null) return;
        current = e.Location;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (start == null || e.Button != MouseButtons.Left) return;
        current = e.Location;
        var selection = Selection;
        // A click without a real drag takes the whole monitor.
        if (selection.Width < 6 || selection.Height < 6) selection = ClientRectangle;
        var crop = new Bitmap(selection.Width, selection.Height);
        using (var g = Graphics.FromImage(crop))
        {
            var source = new Rectangle(screen.X - virtualOrigin.X + selection.X, screen.Y - virtualOrigin.Y + selection.Y, selection.Width, selection.Height);
            g.DrawImage(shot, new Rectangle(Point.Empty, selection.Size), source, GraphicsUnit.Pixel);
        }
        Finish(crop);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Finish(null);
    }

    public void Finish(Bitmap? crop)
    {
        if (finished) return;
        finished = true;
        done(crop);
    }
}
