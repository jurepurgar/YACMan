using System.Windows.Forms;
using Xunit;

namespace YACMan.App.Tests;

public sealed class ReleaseNotesTests
{
    [Fact]
    public void EmbeddedNotesContainCurrentReleaseWithoutDownloadSection()
    {
        string notes = ReleaseNotes.Read();
        Assert.Contains($"YACMan {ReleaseNotes.CurrentVersion}", notes);
        Assert.DoesNotContain("## Download", notes);
        Assert.DoesNotContain("winget install YACMan", notes);
    }

    [Fact]
    public void FormattingRemovesOnlyDownloadSectionAndRetainsOtherSections()
    {
        const string input = "# Release\n\nIntro **bold**.\n## Download\nIgnore me\n## Other\n[Guide](https://example.com)\n";
        string notes = ReleaseNotes.Format(input);
        Assert.Contains("Intro bold.", notes);
        Assert.DoesNotContain("Ignore me", notes);
        Assert.Contains("Other", notes);
        Assert.Contains("Guide (https://example.com)", notes);
    }

    [Fact]
    public async Task DialogDisplaysNotesAndAllowsPreferenceChangeWhenResized()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                string notes = string.Join('\n', Enumerable.Repeat("Release notes", 100));
                using WhatsNewDialog dialog = new(notes, false);
                dialog.Show();
                Application.DoEvents();
                Assert.False(dialog.MinimizeBox);
                Assert.False(dialog.MaximizeBox);
                Assert.Equal(FormBorderStyle.Sizable, dialog.FormBorderStyle);
                TableLayoutPanel layout = Assert.IsType<TableLayoutPanel>(Assert.Single(dialog.Controls.Cast<Control>()));
                RichTextBox content = Assert.IsType<RichTextBox>(layout.GetControlFromPosition(0, 0));
                CheckBox checkbox = Assert.IsType<CheckBox>(layout.GetControlFromPosition(0, 1));
                Assert.Equal(notes, content.Text);
                Assert.True(content.ReadOnly);
                Assert.Equal(RichTextBoxScrollBars.Vertical, content.ScrollBars);
                content.Select(content.TextLength, 0);
                content.ScrollToCaret();
                Assert.True(content.GetPositionFromCharIndex(0).Y < 0);
                checkbox.Checked = true;
                Assert.True(dialog.SuppressWhatsNew);
                dialog.ClientSize = dialog.MinimumSize;
                dialog.PerformLayout();
                layout.PerformLayout();
                Assert.True(content.Bottom <= checkbox.Top);
                Assert.True(checkbox.Right <= layout.ClientSize.Width);
                dialog.Close();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    [Theory]
    [InlineData(null, true, false, true)]
    [InlineData(null, false, false, false)]
    [InlineData(null, true, true, false)]
    [InlineData("1.3.0", true, false, true)]
    [InlineData("1.4.0", true, false, false)]
    [InlineData("1.5.0", true, false, false)]
    public void StartupRespectsInstallStateAndPreference(string? previous, bool existing, bool suppressed, bool expected)
    {
        Assert.Equal(expected, ReleaseNotes.ShouldShow(previous, new Version(1, 4, 0), existing, suppressed));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("1.3.0", true)]
    [InlineData("1.4.0", false)]
    [InlineData("1.5.0", false)]
    public void OnlyNewerVersionsAreShown(string? previous, bool expected)
    {
        Assert.Equal(expected, ReleaseNotes.IsNewVersion(previous, new Version(1, 4, 0)));
    }
}
