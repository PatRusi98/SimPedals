using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SimPedals.App.Views.Services;

/// <summary>A small modal dialog: optional message, optional text box, and a row of buttons.</summary>
internal sealed class DialogWindow : Window
{
    private readonly TextBox? _input;

    public DialogWindow(string title, string? message, IReadOnlyList<string> buttons, int defaultButton, int cancelButton, string? initialText = null)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        MinWidth = 360;
        MaxWidth = 600;
        Background = new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x26));
        Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));

        var panel = new StackPanel { Margin = new Thickness(16) };
        if (message is not null)
        {
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        }
        if (initialText is not null)
        {
            _input = new TextBox { Text = initialText, MinWidth = 320, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 0, 16) };
            panel.Children.Add(_input);
            Loaded += (_, _) =>
            {
                _input.Focus();
                _input.SelectAll();
            };
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Count; i++)
        {
            int index = i;
            var button = new Button
            {
                Content = buttons[i],
                MinWidth = 80,
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = i == defaultButton,
                IsCancel = i == cancelButton,
            };
            button.Click += (_, _) =>
            {
                Result = index;
                DialogResult = true;
            };
            row.Children.Add(button);
        }
        panel.Children.Add(row);
        Content = panel;
    }

    /// <summary>Index of the button that closed the dialog, or -1 when it was closed otherwise.</summary>
    public int Result { get; private set; } = -1;

    public string? Text => _input?.Text;
}
