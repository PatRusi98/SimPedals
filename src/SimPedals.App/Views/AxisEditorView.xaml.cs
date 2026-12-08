using System.Windows.Controls;
using System.Windows.Input;

namespace SimPedals.App.Views;

public partial class AxisEditorView : UserControl
{
    public AxisEditorView() => InitializeComponent();

    /// <summary>Enter commits a number box like losing focus does (an invalid value reverts).</summary>
    private void OnNumberBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        box.SelectAll();
        e.Handled = true;
    }
}
