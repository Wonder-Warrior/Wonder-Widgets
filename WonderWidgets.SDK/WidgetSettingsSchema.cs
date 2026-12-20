using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace WonderWidgets.SDK;

/// <summary>
/// Precision Matte discrete integer stepper ([ Label     -  12 px  + ]) with JetBrains Mono tabular readout.
/// Supports click and press-and-hold repeat.
/// </summary>
public sealed class WonderStepper : Control
{
    private readonly int _min, _max, _step;
    private readonly string _suffix;
    private int _val;
    private int _hoverBtn; // 1 = minus, 2 = plus
    private bool _hover;
    private int _heldDir;
    private readonly System.Windows.Forms.Timer _repeatTimer;

    public event Action<int>? ValueChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _val;
        set
        {
            int c = Math.Clamp(value, _min, _max);
            if (_val != c) { _val = c; Invalidate(); }
        }
    }

    public WonderStepper(string label, int min, int max, int initial, int step = 1, string suffix = "", int width = 220)
    {
        Text = label;
        _min = min;
        _max = max;
        _step = Math.Max(1, step);
        _suffix = suffix;
        _val = Math.Clamp(initial, min, max);
        Size = new Size(width, 34);
        BackColor = WonderTheme.Surface1;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        _repeatTimer = new System.Windows.Forms.Timer { Interval = 320 };
        _repeatTimer.Tick += (_, _) =>
        {
            if (_heldDir == 0) { _repeatTimer.Stop(); return; }
            _repeatTimer.Interval = 55;
            StepBy(_heldDir * _step);
        };
    }

    private RectangleF MinusRect => new(Width - 102f, 5f, 24f, 24f);
    private RectangleF PlusRect => new(Width - 30f, 5f, 24f, 24f);

    private void StepBy(int delta)
    {
        int next = Math.Clamp(_val + delta, _min, _max);
        if (next != _val)
        {
            _val = next;
            Invalidate();
            ValueChanged?.Invoke(_val);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int b = MinusRect.Contains(e.X, e.Y) ? 1 : (PlusRect.Contains(e.X, e.Y) ? 2 : 0);
        if (b != _hoverBtn)
        {
            _hoverBtn = b;
            Cursor = b > 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_heldDir == 0)
        {
            _hover = false;
            _hoverBtn = 0;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int dir = MinusRect.Contains(e.X, e.Y) ? -1 : (PlusRect.Contains(e.X, e.Y) ? 1 : 0);
        if (dir != 0)
        {
            _heldDir = dir;
            Capture = true;
            StepBy(dir * _step);
            _repeatTimer.Interval = 320;
            _repeatTimer.Start();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_heldDir != 0)
        {
            _heldDir = 0;
            _repeatTimer.Stop();
            _repeatTimer.Interval = 320;
            if (Capture) Capture = false;
        }
        base.OnMouseUp(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _repeatTimer.Stop();
            _repeatTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);
        using var bg = new SolidBrush(WonderTheme.Surface2);
        using var bd = new Pen(_hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        using var fmtL = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        using var lblBr = new SolidBrush(_hover ? WonderTheme.TextPrimary : WonderTheme.TextSecondary);
        g.DrawString(Text, WonderTheme.FontSmall, lblBr, new RectangleF(10, 0, MathF.Max(20f, Width - 116f), Height), fmtL);

        DrawBtn(g, MinusRect, "−", _hoverBtn == 1 && _val > _min, _val > _min, fmtC);

        using var valBr = new SolidBrush(WonderTheme.TextPrimary);
        g.DrawString($"{_val}{_suffix}", WonderTheme.FontMicro, valBr, new RectangleF(Width - 78f, 0, 48f, Height), fmtC);

        DrawBtn(g, PlusRect, "+", _hoverBtn == 2 && _val < _max, _val < _max, fmtC);
    }

    private static void DrawBtn(Graphics g, RectangleF r, string sym, bool hover, bool enabled, StringFormat fmt)
    {
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusBadge);
        using var bg = new SolidBrush(hover ? WonderTheme.AccentTint : WonderTheme.Surface1);
        using var bd = new Pen(hover ? WonderTheme.AccentBorderTint : WonderTheme.BorderDefault, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);
        using var tb = new SolidBrush(!enabled ? WonderTheme.TextMetadata : (hover ? WonderTheme.Accent : WonderTheme.TextPrimary));
        g.DrawString(sym, WonderTheme.FontSection, tb, r, fmt);
    }
}

public enum SettingSpan { Full = 1, Half = 2, Third = 3 }

public abstract record SettingItem(SettingSpan Span = SettingSpan.Full);

public sealed record SettingAction(
    string Label,
    Action OnClick,
    bool Primary = false,
    bool Danger = false,
    bool RebuildOnClick = false,
    int FixedWidth = 0);

/// <summary>Segmented control for 2–4 mutually exclusive options.</summary>
public sealed record SegmentedItem(
    string Label,
    string[] Options,
    string Value,
    Action<string> OnChanged,
    SettingSpan Span = SettingSpan.Full,
    bool RebuildOnChange = false) : SettingItem(Span);

/// <summary>Continuous range slider with live JetBrains Mono numeric readout.</summary>
public sealed record SliderItem(
    string Label,
    float Min,
    float Max,
    float Value,
    string Suffix,
    int Decimals,
    Action<float>? OnChanged,
    Action<float>? OnCommitted,
    SettingSpan Span = SettingSpan.Half) : SettingItem(Span);

/// <summary>Discrete integer stepper (- / + buttons with tabular numeric readout).</summary>
public sealed record StepperItem(
    string Label,
    int Min,
    int Max,
    int Value,
    int Step,
    string Suffix,
    Action<int> OnChanged,
    SettingSpan Span = SettingSpan.Half) : SettingItem(Span);

/// <summary>Compact dropdown for 5+ options.</summary>
public sealed record DropdownItem(
    string Label,
    string[] Options,
    string Value,
    Action<string> OnChanged,
    SettingSpan Span = SettingSpan.Half,
    bool RebuildOnChange = false) : SettingItem(Span);

/// <summary>Compact color swatch picker.</summary>
public sealed record ColorItem(
    string Label,
    string Hex,
    Action<string> OnChanged,
    SettingSpan Span = SettingSpan.Third) : SettingItem(Span);

/// <summary>Strictly binary on/off switch.</summary>
public sealed record ToggleItem(
    string Label,
    bool Value,
    Action<bool> OnChanged,
    SettingSpan Span = SettingSpan.Half,
    bool RebuildOnChange = false) : SettingItem(Span);

/// <summary>Single-line Precision Matte text input.</summary>
public sealed record TextItem(
    string Label,
    string Value,
    Action<string> OnChanged,
    bool Password = false,
    bool Mono = false,
    SettingSpan Span = SettingSpan.Half) : SettingItem(Span);

/// <summary>Horizontal action button row (e.g. preset actions, browse, auto-center).</summary>
public sealed record ActionRowItem(
    string? Label,
    IReadOnlyList<SettingAction> Actions,
    SettingSpan Span = SettingSpan.Full) : SettingItem(Span);

/// <summary>Secondary explanatory metadata note.</summary>
public sealed record InfoNoteItem(string Text, bool Accent = false) : SettingItem(SettingSpan.Full);

/// <summary>Bespoke interactive editor embedded cleanly inside a standard section.</summary>
public sealed record CustomSlotItem(string? Label, Func<int, Control> BuildControl) : SettingItem(SettingSpan.Full);

/// <summary>
/// Standardized self-contained settings schema declared independently by every widget.
/// Maximum of 3 predictable sections: Appearance, Behavior, Data / Source.
/// </summary>
public sealed class WidgetSettingsSchema
{
    public required string Title { get; init; }
    public required string Version { get; init; }
    public required string Description { get; init; }
    public required Action OnResetDefaults { get; init; }
    public SettingAction? HeaderAction { get; init; }
    public string? InitialStatusText { get; init; }
    public Action<Action<string>?>? BindStatusUpdater { get; init; }
    public Action<Action>? BindRebuild { get; init; }

    public List<SettingItem> Appearance { get; init; } = [];
    public List<SettingItem> Behavior { get; init; } = [];
    public List<SettingItem> DataSource { get; init; } = [];
}

/// <summary>
/// Uniform Precision Matte settings renderer shared across every widget.
/// Zero hardcoded cross-widget conditionals; strict 4px/8px grid, uppercase JetBrains Mono section headers,
/// 1px hairline dividers, and consistent per-widget Reset to defaults.
/// </summary>
public static class WidgetSettingsRenderer
{
    private const int PadX = 16;
    private const int ColGap = 12;
    private const int RowGap = 12;

    public static WonderScrollPanel Render(Func<WidgetSettingsSchema> schemaFactory, int contentWidth)
    {
        int cw = Math.Max(460, contentWidth);
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        Action<Action<string>?>? activeStatusBinder = null;

        void Rebuild(bool preserveScroll)
        {
            try { activeStatusBinder?.Invoke(null); } catch { }
            activeStatusBinder = null;

            var schema = schemaFactory();
            activeStatusBinder = schema.BindStatusUpdater;
            schema.BindRebuild?.Invoke(() => Rebuild(preserveScroll: true));

            var cards = new List<Control>(4)
            {
                BuildHeaderCard(schema, cw, () => Rebuild(preserveScroll: true))
            };

            if (schema.Appearance.Count > 0)
                cards.Add(BuildSectionCard("APPEARANCE", schema.Appearance, cw, () => Rebuild(preserveScroll: true)));

            if (schema.Behavior.Count > 0)
                cards.Add(BuildSectionCard("BEHAVIOR", schema.Behavior, cw, () => Rebuild(preserveScroll: true)));

            if (schema.DataSource.Count > 0)
                cards.Add(BuildSectionCard("DATA / SOURCE", schema.DataSource, cw, () => Rebuild(preserveScroll: true)));

            scroll.SetContent(cards, gap: 12, preserveScroll: preserveScroll);
        }

        scroll.Disposed += (_, _) =>
        {
            try { activeStatusBinder?.Invoke(null); } catch { }
            activeStatusBinder = null;
        };

        Rebuild(preserveScroll: false);
        return scroll;
    }

    private static Control BuildHeaderCard(WidgetSettingsSchema schema, int cw, Action rebuild)
    {
        bool hasStatus = !string.IsNullOrEmpty(schema.InitialStatusText) || schema.BindStatusUpdater != null;
        int cardH = hasStatus ? 98 : 78;

        var card = new Panel { Size = new Size(cw, cardH), BackColor = WonderTheme.Canvas };
        card.Paint += (_, e) =>
        {
            var g = e.Graphics;
            WonderTheme.SetupGfx(g);
            var r = new RectangleF(0.5f, 0.5f, card.Width - 1.5f, card.Height - 1.5f);
            using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusCard);
            using var bg = new SolidBrush(WonderTheme.Surface1);
            using var bd = new Pen(WonderTheme.BorderDefault, 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);

            using var tbPri = new SolidBrush(WonderTheme.TextPrimary);
            WonderTheme.DrawTrackedString(g, schema.Title, WonderTheme.FontTitle, tbPri, PadX, 14f, WonderTheme.TrackingDisplay);
            float tw = WonderTheme.MeasureTrackedWidth(g, schema.Title, WonderTheme.FontTitle, WonderTheme.TrackingDisplay);

            string verStr = $"V{schema.Version}";
            float vw = MathF.Max(44f, WonderTheme.MeasureTrackedWidth(g, verStr, WonderTheme.FontMicro, WonderTheme.TrackingMicro) + 12f);
            var vr = new RectangleF(PadX + tw + 10f, 15f, vw, 18f);
            using (var vp = WonderTheme.RoundRect(vr, WonderTheme.RadiusBadge))
            using (var vbg = new SolidBrush(WonderTheme.Surface2))
            using (var vbd = new Pen(WonderTheme.BorderDefault, 1f))
            using (var vtx = new SolidBrush(WonderTheme.TextSecondary))
            {
                g.FillPath(vbg, vp);
                g.DrawPath(vbd, vp);
                float vtw = WonderTheme.MeasureTrackedWidth(g, verStr, WonderTheme.FontMicro, WonderTheme.TrackingMicro);
                WonderTheme.DrawTrackedString(g, verStr, WonderTheme.FontMicro, vtx, vr.X + (vr.Width - vtw) * 0.5f, vr.Y + 3f, WonderTheme.TrackingMicro);
            }
        };

        int rightX = cw - PadX;
        var btnReset = new WonderButton("Reset to defaults", 132, 30, danger: true)
        {
            Location = new Point(rightX - 132, 14)
        };
        btnReset.Click += (_, _) =>
        {
            schema.OnResetDefaults();
            rebuild();
        };
        card.Controls.Add(btnReset);
        rightX -= 140;

        if (schema.HeaderAction is { } ha)
        {
            int hw = ha.FixedWidth > 0 ? ha.FixedWidth : Math.Max(104, ha.Label.Length * 8 + 24);
            var btnAct = new WonderButton(ha.Label, hw, 30, primary: ha.Primary, danger: ha.Danger)
            {
                Location = new Point(rightX - hw, 14)
            };
            btnAct.Click += (_, _) =>
            {
                ha.OnClick();
                if (ha.RebuildOnClick) rebuild();
            };
            card.Controls.Add(btnAct);
            rightX -= hw + 8;
        }

        var lblDesc = new Label
        {
            Text = schema.Description,
            Location = new Point(PadX, 42),
            Size = new Size(Math.Max(200, cw - PadX * 2), 20),
            ForeColor = WonderTheme.TextSecondary,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        };
        card.Controls.Add(lblDesc);

        if (hasStatus)
        {
            var lblStatus = new Label
            {
                Text = schema.InitialStatusText ?? "",
                Location = new Point(PadX, 66),
                Size = new Size(Math.Max(200, cw - PadX * 2), 20),
                ForeColor = WonderTheme.Accent,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontMicro
            };
            card.Controls.Add(lblStatus);

            schema.BindStatusUpdater?.Invoke(text =>
            {
                if (lblStatus.IsDisposed || !lblStatus.IsHandleCreated) return;
                try
                {
                    lblStatus.BeginInvoke(() =>
                    {
                        if (!lblStatus.IsDisposed) lblStatus.Text = text;
                    });
                }
                catch { }
            });
        }

        return card;
    }

    private static Control BuildSectionCard(string sectionHeader, List<SettingItem> items, int cw, Action rebuild)
    {
        int innerW = cw - PadX * 2;
        var builtControls = new List<Control>();
        int y = 48;

        int i = 0;
        while (i < items.Count)
        {
            var first = items[i];
            int cols = (int)first.Span;

            if (cols <= 1 || first is InfoNoteItem or CustomSlotItem)
            {
                int h = AddItemControl(builtControls, first, PadX, y, innerW, rebuild);
                y += h + RowGap;
                i++;
                continue;
            }

            // Pack up to `cols` consecutive items of the same span onto one aligned row
            int rowCount = 1;
            while (rowCount < cols && (i + rowCount) < items.Count && (int)items[i + rowCount].Span == cols)
                rowCount++;

            int cellW = (innerW - ColGap * (cols - 1)) / cols;
            int maxH = 0;
            for (int c = 0; c < rowCount; c++)
            {
                int cx = PadX + c * (cellW + ColGap);
                int w = (c == cols - 1) ? (innerW - c * (cellW + ColGap)) : cellW;
                int h = AddItemControl(builtControls, items[i + c], cx, y, w, rebuild);
                if (h > maxH) maxH = h;
            }
            y += maxH + RowGap;
            i += rowCount;
        }

        int cardH = y + 4;
        var card = new Panel { Size = new Size(cw, cardH), BackColor = WonderTheme.Canvas };
        card.Paint += (_, e) =>
        {
            var g = e.Graphics;
            WonderTheme.SetupGfx(g);
            var r = new RectangleF(0.5f, 0.5f, card.Width - 1.5f, card.Height - 1.5f);
            using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusCard);
            using var bg = new SolidBrush(WonderTheme.Surface1);
            using var bd = new Pen(WonderTheme.BorderDefault, 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);

            using var hBr = new SolidBrush(WonderTheme.TextMetadata);
            WonderTheme.DrawTrackedString(g, sectionHeader, WonderTheme.FontMicro, hBr, PadX, 12f, WonderTheme.TrackingMicro);

            using var div = new Pen(WonderTheme.BorderDefault, 1f);
            g.DrawLine(div, 1f, 34f, card.Width - 2f, 34f);
        };
        card.Controls.AddRange([.. builtControls]);
        return card;
    }

    private static int AddItemControl(List<Control> target, SettingItem item, int x, int y, int width, Action rebuild)
    {
        switch (item)
        {
            case SegmentedItem seg:
            {
                int cy = y;
                if (!string.IsNullOrEmpty(seg.Label))
                {
                    target.Add(MakeMicroLabel(seg.Label, x, cy, width));
                    cy += 18;
                }
                var ctrl = new WonderPillSelector(seg.Options, seg.Value, width, 32) { Location = new Point(x, cy) };
                ctrl.SelectionChanged += v =>
                {
                    seg.OnChanged(v);
                    if (seg.RebuildOnChange) rebuild();
                };
                target.Add(ctrl);
                return (cy - y) + 32;
            }

            case SliderItem sl:
            {
                var ctrl = new WonderSlider(sl.Label, sl.Min, sl.Max, sl.Value, sl.Suffix, sl.Decimals, width)
                {
                    Location = new Point(x, y)
                };
                if (sl.OnChanged != null) ctrl.ValueChanged += v => sl.OnChanged(v);
                if (sl.OnCommitted != null) ctrl.ValueCommitted += v => sl.OnCommitted(v);
                target.Add(ctrl);
                return 42;
            }

            case StepperItem st:
            {
                var ctrl = new WonderStepper(st.Label, st.Min, st.Max, st.Value, st.Step, st.Suffix, width)
                {
                    Location = new Point(x, y)
                };
                ctrl.ValueChanged += v => st.OnChanged(v);
                target.Add(ctrl);
                return 34;
            }

            case DropdownItem dd:
            {
                int cy = y;
                if (!string.IsNullOrEmpty(dd.Label))
                {
                    target.Add(MakeMicroLabel(dd.Label, x, cy, width));
                    cy += 18;
                }
                var ctrl = new WonderDropdown(dd.Options, dd.Value, width, 34) { Location = new Point(x, cy) };
                ctrl.SelectionChanged += v =>
                {
                    dd.OnChanged(v);
                    if (dd.RebuildOnChange) rebuild();
                };
                target.Add(ctrl);
                return (cy - y) + 34;
            }

            case ColorItem col:
            {
                var ctrl = new WonderColorChip(col.Label, col.Hex, width) { Location = new Point(x, y) };
                ctrl.ColorPicked += hex => col.OnChanged(hex);
                target.Add(ctrl);
                return 34;
            }

            case ToggleItem tog:
            {
                var ctrl = new WonderToggle(tog.Label, tog.Value, width) { Location = new Point(x, y) };
                ctrl.Toggled += v =>
                {
                    tog.OnChanged(v);
                    if (tog.RebuildOnChange) rebuild();
                };
                target.Add(ctrl);
                return 28;
            }

            case TextItem txt:
            {
                int cy = y;
                if (!string.IsNullOrEmpty(txt.Label))
                {
                    target.Add(MakeMicroLabel(txt.Label, x, cy, width));
                    cy += 18;
                }
                var ctrl = new WonderTextBox(txt.Value, width, v => txt.OnChanged(v), password: txt.Password, mono: txt.Mono, height: 34)
                {
                    Location = new Point(x, cy)
                };
                target.Add(ctrl);
                return (cy - y) + 34;
            }

            case ActionRowItem row:
            {
                int cy = y;
                if (!string.IsNullOrEmpty(row.Label))
                {
                    target.Add(MakeMicroLabel(row.Label, x, cy, width));
                    cy += 18;
                }
                int count = row.Actions.Count;
                if (count == 0) return cy - y;

                int fixedSum = 0;
                int flexCount = 0;
                foreach (var a in row.Actions)
                {
                    if (a.FixedWidth > 0) fixedSum += a.FixedWidth;
                    else flexCount++;
                }
                int totalGap = 8 * (count - 1);
                int flexW = flexCount > 0 ? Math.Max(64, (width - fixedSum - totalGap) / flexCount) : 0;

                int bx = x;
                for (int idx = 0; idx < count; idx++)
                {
                    var act = row.Actions[idx];
                    int bw = act.FixedWidth > 0
                        ? act.FixedWidth
                        : (idx == count - 1 ? Math.Max(64, x + width - bx) : flexW);
                    var btn = new WonderButton(act.Label, bw, 32, primary: act.Primary, danger: act.Danger)
                    {
                        Location = new Point(bx, cy)
                    };
                    btn.Click += (_, _) =>
                    {
                        act.OnClick();
                        if (act.RebuildOnClick) rebuild();
                    };
                    target.Add(btn);
                    bx += bw + 8;
                }
                return (cy - y) + 32;
            }

            case InfoNoteItem note:
            {
                int h = note.Text.Length > 92 ? 36 : 20;
                target.Add(new Label
                {
                    Text = note.Text,
                    Location = new Point(x, y),
                    Size = new Size(width, h),
                    ForeColor = note.Accent ? WonderTheme.Accent : WonderTheme.TextMetadata,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                return h;
            }

            case CustomSlotItem slot:
            {
                int cy = y;
                if (!string.IsNullOrEmpty(slot.Label))
                {
                    target.Add(MakeMicroLabel(slot.Label, x, cy, width));
                    cy += 18;
                }
                var ctrl = slot.BuildControl(width);
                ctrl.Location = new Point(x, cy);
                target.Add(ctrl);
                return (cy - y) + ctrl.Height;
            }

            default:
                return 0;
        }
    }

    private static Label MakeMicroLabel(string text, int x, int y, int width) => new()
    {
        Text = text.ToUpperInvariant(),
        Location = new Point(x, y),
        Size = new Size(width, 16),
        ForeColor = WonderTheme.TextMetadata,
        BackColor = Color.Transparent,
        Font = WonderTheme.FontMicro
    };
}
