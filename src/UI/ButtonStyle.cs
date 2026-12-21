namespace AppRelo.UI;

/// <summary>The look of ordinary (non-primary) buttons: flat, white, thin grey border, light blue hover.</summary>
internal static class ButtonStyle
{
    private static readonly Color Border = Color.FromArgb(196, 202, 212);
    private static readonly Color Hover = Color.FromArgb(232, 240, 250);
    private static readonly Color Down = Color.FromArgb(214, 228, 245);

    public static void Neutral(Button button)
    {
        if (button.FlatStyle == FlatStyle.Flat) return; // already styled (primary or icon buttons)
        if (Theme.HighContrast) return;                  // keep the system button in high contrast
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.BackColor = Color.White;
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.MouseOverBackColor = Hover;
        button.FlatAppearance.MouseDownBackColor = Down;
        button.Cursor = Cursors.Hand;
        button.Padding = new Padding(8, 2, 8, 2);
        button.MinimumSize = new Size(0, button.Font.Height + 12);
        void Paint() { button.ForeColor = button.Enabled ? Color.FromArgb(32, 40, 52) : Color.FromArgb(150, 156, 166); button.BackColor = button.Enabled ? Color.White : Color.FromArgb(240, 242, 245); }
        button.EnabledChanged += (_, _) => Paint();
        Paint();
    }

    /// <summary>Styles every plain button under <paramref name="root"/>.</summary>
    public static void NeutralAll(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (c is Button b) Neutral(b);
            else NeutralAll(c);
        }
    }
}
