using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RevitGridScopeTrim
{
    internal sealed class ChoiceDialog<T> : Form
    {
        private readonly IReadOnlyList<(T Value, string Label)> choices;
        private readonly ComboBox picker = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            MaxDropDownItems = 16
        };

        public ChoiceDialog(string prompt, IReadOnlyList<(T Value, string Label)> choices, int initialIndex, bool canGoBack = false)
        {
            this.choices = choices;
            Text = TrimGridsCommand.Title;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(620, 112);
            MinimumSize = new Size(500, 150);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;

            picker.Items.AddRange(choices.Select(choice => choice.Label).ToArray());
            var ok = new Button { Text = "Продолжить", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
            buttons.Controls.AddRange(new Control[] { cancel, ok });
            if (canGoBack)
                buttons.Controls.Add(new Button { Text = "Назад", DialogResult = DialogResult.Retry, AutoSize = true });

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = prompt, AutoSize = true }, 0, 0);
            layout.Controls.Add(picker, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);

            AcceptButton = ok;
            CancelButton = cancel;
            picker.SelectedIndexChanged += (sender, args) => ok.Enabled = picker.SelectedIndex >= 0;
            picker.SelectedIndex = initialIndex;
            ok.Enabled = picker.SelectedIndex >= 0;
        }

        public T SelectedValue => choices[picker.SelectedIndex].Value;
    }
}
