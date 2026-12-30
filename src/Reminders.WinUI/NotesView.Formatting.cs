using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Reminders.Core;
using Windows.System;

namespace Reminders.Windows;

public sealed partial class NotesView
{
    private bool previewOnly;
    private float bodySize;
    private float TitleSize => bodySize * 1.4f;

    private string Text
    {
        get
        {
            // UseLf omits RichEdit's synthetic final paragraph mark. An
            // explicit trailing newline in the note is part of its content.
            Body.TextDocument.GetText(TextGetOptions.UseLf, out var text);
            return text;
        }
    }

    private void LoadDocument(Note? note, NoteList? tail = null)
    {
        var document = Body.TextDocument;
        var text = note?.Body ?? "";
        markup = new(text, note?.Spans ?? []);
        if (markup.Starts[^1] == text.Length) markup.Rows[^1] = tail;
        // Selection and save both lock the editor. RichEdit also blocks
        // programmatic SetText in this state. Restore the lock synchronously.
        var readOnly = Body.IsReadOnly;
        Body.IsReadOnly = false;
        // Our undo snapshots include the list IDs and links alongside the text.
        document.UndoLimit = 0;
        try
        {
            document.SetText(TextSetOptions.None, text.Replace('\n', '\r'));
            var normal = document.GetDefaultCharacterFormat();
            bodySize = normal.Size;
            // Reset the insertion format on the final paragraph mark too.
            document.GetRange(0, text.Length + 1).CharacterFormat = normal;
            foreach (var span in note?.Spans ?? [])
            {
                if (span.Style == NoteStyle.Plain) continue;
                var format = document.GetRange(span.Start, span.Start + span.Length).CharacterFormat;
                if (span.Style.HasFlag(NoteStyle.Title)) format.Size = TitleSize;
                if (span.Style.HasFlag(NoteStyle.Bold)) format.Bold = FormatEffect.On;
                if (span.Style.HasFlag(NoteStyle.Italic)) format.Italic = FormatEffect.On;
                if (span.Style.HasFlag(NoteStyle.Underline)) format.Underline = UnderlineType.Single;
            }
            RenderMarkup(true);
            document.Selection.SetRange(0, 0);
            if (text.Length == 0) document.Selection.CharacterFormat = normal;
            // Refuse to write if RichEdit normalized an unsupported sequence.
            try { previewOnly = note?.Editable == 1 && (Text != text || Changes(note).Formats.Length > 0); }
            catch (InvalidDataException) { previewOnly = true; }
        }
        finally
        {
            Body.IsReadOnly = readOnly;
        }
    }

    private bool HasTitle => Body.TextDocument.GetRange(0, 1).CharacterFormat.Size > (bodySize + TitleSize) / 2;

    private NoteChanges Changes(Note? basis)
    {
        var text = Text;
        var layout = markup.Rebase(text, Body.TextDocument.Selection.EndPosition);
        return NoteChanges.Between(basis?.Body ?? "", basis?.Spans ?? [], text, layout.Combine(ReadStyles(text)));
    }

    private NoteSpan[] ReadStyles(string text)
    {
        var spans = new List<NoteSpan>();
        void Read(int start, int end, NoteStyle style)
        {
            if (start >= end) return;
            var format = Body.TextDocument.GetRange(start, end).CharacterFormat;
            var bold = format.Bold;
            var italic = format.Italic;
            var underline = format.Underline;
            // Query uniform ranges in one call. RichEdit reports Undefined
            // for mixed selection properties. Bisect only those ranges.
            if (bold == FormatEffect.Undefined || italic == FormatEffect.Undefined || underline == UnderlineType.Undefined)
            {
                var mid = start + (end - start) / 2;
                if (char.IsLowSurrogate(text[mid])) mid++;
                if (mid <= start || mid >= end) throw new InvalidDataException();
                Read(start, mid, style);
                Read(mid, end, style);
                return;
            }
            if (bold == FormatEffect.On) style |= NoteStyle.Bold;
            if (italic == FormatEffect.On) style |= NoteStyle.Italic;
            if (underline == UnderlineType.Single) style |= NoteStyle.Underline;
            if (style != NoteStyle.Plain) spans.Add(new(start, end - start, style));
        }
        int newline = text.IndexOf('\n');
        int titleEnd = text.Length == 0 || !HasTitle ? 0 : newline < 0 ? text.Length : newline + 1;
        Read(0, titleEnd, NoteStyle.Title);
        Read(titleEnd, text.Length, NoteStyle.Plain);
        return spans.ToArray();
    }

    private void UpdateFormatting()
    {
        if (binding || Body == null || Formatting.Visibility == Visibility.Collapsed) return;
        var format = Body.TextDocument.Selection.CharacterFormat;
        BoldFormat.IsEnabled = ItalicFormat.IsEnabled = UnderlineFormat.IsEnabled = !Body.IsReadOnly;
        UpdateListCommands();
        TitleFormat.IsEnabled = !Body.IsReadOnly && markup.Rows[0] == null && Body.TextDocument.GetRange(0, 1).Text != "\r";
        TitleFormat.IsChecked = TitleFormat.IsEnabled && HasTitle;
        BoldFormat.IsChecked = format.Bold == FormatEffect.On;
        ItalicFormat.IsChecked = format.Italic == FormatEffect.On;
        UnderlineFormat.IsChecked = format.Underline == UnderlineType.Single;
    }

    private void BodySelectionChanged(object sender, RoutedEventArgs args)
    {
        if (binding || Body == null || Body.IsReadOnly) return;
        var selection = Body.TextDocument.Selection;
        // Pressing Enter after a title otherwise carries its display size
        // into newly typed body text. Change only the insertion format.
        if (selection.StartPosition > 0 && selection.StartPosition == selection.EndPosition &&
            selection.CharacterFormat.Size > (bodySize + TitleSize) / 2 &&
            Body.TextDocument.GetRange(selection.StartPosition - 1, selection.StartPosition).Text == "\r")
            selection.CharacterFormat.Size = bodySize;
        UpdateFormatting();
    }

    private void BodyPaste(object sender, TextControlPasteEventArgs args)
    {
        args.Handled = true;
        const int unicodeText = 13; // CF_UNICODETEXT. Never import embedded objects or arbitrary RTF.
        var selection = Body.TextDocument.Selection;
        if (!Body.IsReadOnly && selection.CanPaste(unicodeText)) selection.Paste(unicodeText);
    }

    private void FormatShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ApplyFormat(sender.Key == VirtualKey.B ? BoldFormat : sender.Key == VirtualKey.I ? ItalicFormat : UnderlineFormat);
    }

    private void FormatClicked(object sender, RoutedEventArgs args) => ApplyFormat((ToggleButton)sender);

    private void ApplyFormat(ToggleButton command)
    {
        if (Body.IsReadOnly) return;
        var document = Body.TextDocument;
        var format = document.Selection.CharacterFormat;
        if (command == TitleFormat)
        {
            var text = Text;
            int newline = text.IndexOf('\n');
            var range = document.GetRange(0, newline < 0 ? text.Length : newline + 1);
            range.CharacterFormat.Size = HasTitle ? bodySize : TitleSize;
        }
        else if (command == BoldFormat) format.Bold = format.Bold == FormatEffect.On ? FormatEffect.Off : FormatEffect.On;
        else if (command == ItalicFormat) format.Italic = format.Italic == FormatEffect.On ? FormatEffect.Off : FormatEffect.On;
        else format.Underline = format.Underline == UnderlineType.Single ? UnderlineType.None : UnderlineType.Single;
        Body.Focus(FocusState.Programmatic);
        RecordChange();
    }
}
