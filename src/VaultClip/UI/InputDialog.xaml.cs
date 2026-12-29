using System.Windows;

namespace VaultClip.UI;

public partial class InputDialog : Window
{
    private readonly bool _isPassword;
    private readonly bool _requireConfirm;

    public string Value { get; private set; } = string.Empty;

    private InputDialog(string title, string prompt, string okLabel, bool isPassword, bool requireConfirm, string initialValue = "")
    {
        InitializeComponent();
        _isPassword = isPassword;
        _requireConfirm = requireConfirm;

        TitleText.Text = title;
        PromptText.Text = prompt;
        OkButton.Content = okLabel;

        if (isPassword)
        {
            SecretInput.Visibility = Visibility.Visible;
            if (requireConfirm) ConfirmInput.Visibility = Visibility.Visible;
            Loaded += (_, _) => SecretInput.Focus();
        }
        else
        {
            PlainInput.Visibility = Visibility.Visible;
            PlainInput.Text = initialValue;
            Loaded += (_, _) => { PlainInput.Focus(); PlainInput.SelectAll(); };
        }
    }

    public static string? ShowText(Window? owner, string title, string prompt, string okLabel = "Save", string initial = "")
    {
        var dlg = new InputDialog(title, prompt, okLabel, isPassword: false, requireConfirm: false, initial) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.Value : null;
    }

    public static string? ShowPassword(Window? owner, string title, string prompt, string okLabel = "Unlock", bool confirm = false)
    {
        var dlg = new InputDialog(title, prompt, okLabel, isPassword: true, requireConfirm: confirm) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.Value : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_isPassword)
        {
            var pw = SecretInput.Password;
            if (string.IsNullOrEmpty(pw))
            {
                ShowError("Please enter a passphrase.");
                return;
            }
            if (_requireConfirm && pw.Length < 4)
            {
                ShowError("Use at least 4 characters.");
                return;
            }
            if (_requireConfirm && pw != ConfirmInput.Password)
            {
                ShowError("Passphrases do not match.");
                return;
            }
            Value = pw;
        }
        else
        {
            var txt = PlainInput.Text.Trim();
            if (string.IsNullOrEmpty(txt))
            {
                ShowError("Value cannot be empty.");
                return;
            }
            Value = txt;
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }
}
