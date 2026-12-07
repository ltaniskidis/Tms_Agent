using System.Windows;
using System.Windows.Controls;

namespace Tms.Agent.Wpf.Helpers
{
    /// <summary>
    /// Enables two-way data binding for WPF PasswordBox.Password without exposing plain-text characters in the UI.
    /// </summary>
    public static class PasswordBoxHelper
    {
        public static readonly DependencyProperty BoundPasswordProperty =
            DependencyProperty.RegisterAttached(
                "BoundPassword",
                typeof(string),
                typeof(PasswordBoxHelper),
                new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundPasswordChanged));

        public static readonly DependencyProperty BindPasswordProperty =
            DependencyProperty.RegisterAttached(
                "BindPassword",
                typeof(bool),
                typeof(PasswordBoxHelper),
                new PropertyMetadata(false, OnBindPasswordChanged));

        private static readonly DependencyProperty UpdatingPasswordProperty =
            DependencyProperty.RegisterAttached(
                "UpdatingPassword",
                typeof(bool),
                typeof(PasswordBoxHelper),
                new PropertyMetadata(false));

        public static string GetBoundPassword(DependencyObject dp) => (string)dp.GetValue(BoundPasswordProperty);
        public static void SetBoundPassword(DependencyObject dp, string value) => dp.SetValue(BoundPasswordProperty, value ?? string.Empty);

        public static bool GetBindPassword(DependencyObject dp) => (bool)dp.GetValue(BindPasswordProperty);
        public static void SetBindPassword(DependencyObject dp, bool value) => dp.SetValue(BindPasswordProperty, value);

        private static bool GetUpdatingPassword(DependencyObject dp) => (bool)dp.GetValue(UpdatingPasswordProperty);
        private static void SetUpdatingPassword(DependencyObject dp, bool value) => dp.SetValue(UpdatingPasswordProperty, value);

        private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not PasswordBox passwordBox || !GetBindPassword(passwordBox))
            {
                return;
            }

            if (GetUpdatingPassword(passwordBox))
            {
                return;
            }

            string newPassword = e.NewValue as string ?? string.Empty;
            if (passwordBox.Password != newPassword)
            {
                SetUpdatingPassword(passwordBox, true);
                try
                {
                    passwordBox.Password = newPassword;
                }
                finally
                {
                    SetUpdatingPassword(passwordBox, false);
                }
            }
        }

        private static void OnBindPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not PasswordBox passwordBox)
            {
                return;
            }

            if ((bool)e.OldValue)
            {
                passwordBox.PasswordChanged -= HandlePasswordChanged;
            }

            if ((bool)e.NewValue)
            {
                passwordBox.PasswordChanged += HandlePasswordChanged;
                string initial = GetBoundPassword(passwordBox) ?? string.Empty;
                if (passwordBox.Password != initial)
                {
                    SetUpdatingPassword(passwordBox, true);
                    try
                    {
                        passwordBox.Password = initial;
                    }
                    finally
                    {
                        SetUpdatingPassword(passwordBox, false);
                    }
                }
            }
        }

        private static void HandlePasswordChanged(object sender, RoutedEventArgs e)
        {
            if (sender is not PasswordBox passwordBox || GetUpdatingPassword(passwordBox))
            {
                return;
            }

            SetUpdatingPassword(passwordBox, true);
            try
            {
                SetBoundPassword(passwordBox, passwordBox.Password);
            }
            finally
            {
                SetUpdatingPassword(passwordBox, false);
            }
        }
    }
}
