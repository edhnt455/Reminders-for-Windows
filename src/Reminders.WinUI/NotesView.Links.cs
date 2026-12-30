using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Reminders.Core;
using Reminders.Windows.Services;
using Windows.System;

namespace Reminders.Windows;

public sealed partial class NotesView
{
    private (int Start, int End, string? Url) LinkRange()
    {
        var selection = Body.TextDocument.Selection;
        var links = markup.Links;
        int start = Math.Min(selection.StartPosition, links.Length), end = Math.Min(selection.EndPosition, links.Length);
        var url = start < links.Length ? links[start] : null;
        if (start == end)
        {
            if (url == null && start > 0) url = links[start - 1];
            if (url != null)
            {
                while (start > 0 && links[start - 1] == url) start--;
                while (end < links.Length && links[end] == url) end++;
            }
        }
        else if (url != null)
            for (int i = start; i < end; i++) if (links[i] != url) return (start, end, null);
        return (start, end, url);
    }

    // RichEdit hyperlink fields contain hidden instructions and change text
    // offsets. Use display color only and keep the URL out of the text.
    private void PaintLinks()
    {
        var document = Body.TextDocument;
        document.GetRange(0, markup.Text.Length + 1).CharacterFormat.ForegroundColor = document.GetDefaultCharacterFormat().ForegroundColor;
        for (int i = 0; i < markup.Links.Length;)
        {
            if (markup.Links[i] == null) { i++; continue; }
            var start = i++;
            while (i < markup.Links.Length && markup.Links[i] == markup.Links[start]) i++;
            document.GetRange(start, i).CharacterFormat.ForegroundColor = ((SolidColorBrush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"]).Color;
        }
    }

    private void LinkShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        LinkClicked(sender, null!);
    }

    private void LinkClicked(object sender, RoutedEventArgs args)
    {
        if (Body.IsReadOnly) return;
        RecordChange();
        var (start, end, url) = LinkRange();
        var basis = markup;
        var selected = basis.Text[start..end];
        UpdateFormatting();
        if (selected.Contains('\n')) { Status.Text = L10n.Get("NotesLinkLine"); return; }
        var input = new TextBox { PlaceholderText = "https://", Text = url ?? (NoteChanges.SafeLink(selected) ? selected : ""), MaxLength = 4096 };
        var panel = new StackPanel { Spacing = 8, Width = Math.Clamp(ActualWidth - 80, 170, 300) };
        var flyout = new Flyout { Content = panel };
        panel.Children.Add(input);
        input.Header = L10n.Get("NotesLink");
        var apply = new Button
        {
            Content = L10n.Get("Done"), Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = NoteChanges.SafeLink(input.Text)
        };
        panel.Children.Add(apply);
        void Commit(string? value)
        {
            flyout.Hide();
            if (markup == basis && !Body.IsReadOnly) SetLink(start, end, value);
        }
        apply.Click += (_, _) => Commit(input.Text);
        input.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || !apply.IsEnabled) return;
            e.Handled = true;
            Commit(input.Text);
        };
        if (url != null)
        {
            var open = new Button { Content = L10n.Get("NotesOpenLink"), HorizontalAlignment = HorizontalAlignment.Stretch };
            open.Click += async (_, _) =>
            {
                if (!NoteChanges.SafeLink(input.Text)) return;
                try { await Launcher.LaunchUriAsync(new Uri(input.Text)); }
                catch (Exception ex) { Error(ex); }
            };
            var remove = new Button { Content = L10n.Get("NotesUnlink"), HorizontalAlignment = HorizontalAlignment.Stretch };
            remove.Click += (_, _) => Commit(null);
            panel.Children.Add(open);
            panel.Children.Add(remove);
            input.TextChanged += (_, _) => open.IsEnabled = NoteChanges.SafeLink(input.Text);
        }
        input.TextChanged += (_, _) => apply.IsEnabled = NoteChanges.SafeLink(input.Text);
        flyout.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        flyout.Closed += (_, _) => UpdateFormatting();
        flyout.ShowAt(LinkFormat);
    }

    private void SetLink(int start, int end, string? url)
    {
        if (url != null && !NoteChanges.SafeLink(url)) return;
        if (start == end && url != null)
        {
            binding = true;
            try
            {
                Body.TextDocument.GetRange(start, end).Text = url;
                end += url.Length;
                markup = markup.Rebase(Text, end);
            }
            finally { binding = false; }
        }
        Array.Fill(markup.Links, url, start, end - start);
        Body.TextDocument.Selection.SetRange(start, end);
        CommitMarkup();
    }
}
