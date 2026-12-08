using System.Windows.Controls;
using System.Windows.Input;

namespace SimPedals.App.Views;

public partial class AxisEditorView : UserControl
{
    public AxisEditorView() => InitializeComponent();

    /// <summary>Enter commits a number box like losing focus does.</summary>
    private void OnNumberBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        Commit(box);
        box.SelectAll();
        e.Handled = true;
    }

    private void OnNumberBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box) Commit(box);
    }

    /// <summary>
    /// The binding is Explicit: hands the text to the view model, then shows what it stored, so an invalid or
    /// out-of-range entry is visibly replaced by the current value (and a valid one by its normalised form).
    /// </summary>
    private static void Commit(TextBox box)
    {
        var binding = box.GetBindingExpression(TextBox.TextProperty);
        if (binding is null) return;
        binding.UpdateSource();
        binding.UpdateTarget();
    }
}
