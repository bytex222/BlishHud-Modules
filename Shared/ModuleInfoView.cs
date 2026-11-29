using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Blish_HUD;
using Blish_HUD.Controls;
using Blish_HUD.Graphics.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoGame.Extended.BitmapFonts;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// The settings window's Information and Help tab: the module's player-facing page (profile/profile.md: what it
    /// does, how to use it, features, troubleshooting, credits), less its title, its Settings section (the window shows
    /// those) and lines with links. Without profile.md it shows profile/summary.txt.
    /// The profile files are embedded in the DLL by the csproj (LogicalName profile.md, summary.txt and so on).
    /// </summary>
    internal sealed class ModuleInfoView : View
    {
        protected override void Build(Container buildPanel)
        {
            var page = new MarkdownPage(buildPanel);
            string profile = MarkdownPage.ReadResource("profile.md");
            if (!string.IsNullOrWhiteSpace(profile))
                page.Add(profile, skipSections: new[] { "Settings" });
            else
                page.Add(MarkdownPage.ReadResource("summary.txt") ?? "");
        }
    }

    /// <summary>
    /// The settings window's Updates tab, as Event Table's: what's new in each version, newest first. The current
    /// version's notes are profile/release-notes.md (what's pasted into SSRD); earlier versions' are profile/changelog.md
    /// (optional), each under its "## version" heading. Bumping the version moves the old release notes to the top
    /// of changelog.md.
    /// </summary>
    internal sealed class ModuleUpdatesView : View
    {
        protected override void Build(Container buildPanel)
        {
            var page = new MarkdownPage(buildPanel);
            string notes = MarkdownPage.ReadResource("release-notes.md") ?? "";
            string earlier = MarkdownPage.ReadResource("changelog.md") ?? "";
            page.Add(notes + "\n\n" + earlier, heading: version => $"Version {version}", underlineHeadings: true);
        }
    }

    /// <summary>
    /// A scrolling page of wrapped text built from the bits of Markdown the profile files use: "##" and "###"
    /// headings, paragraphs and "- " and "1. " lists (with indented continuation lines). All text is plain (** marks
    /// are dropped), in Blish HUD's labels and font. Tables and lines with links are left out, and so is a heading with nothing left under it.
    /// </summary>
    internal sealed class MarkdownPage
    {
        private static readonly Logger Logger = Logger.GetLogger<MarkdownPage>();

        private readonly FlowPanel _flow;

        public MarkdownPage(Container buildPanel)
        {
            _flow = SettingsWithValuesView.ScrollingPage(buildPanel, new Vector2(13, 10));
            _flow.ControlPadding = new Vector2(0, 8);
        }

        /// <summary>Keeps a control as wide as the page, less the outer padding each side (clear of the scrollbar) and <paramref name="less"/>.</summary>
        private T Fit<T>(T control, int less = 0) where T : Control
        {
            SettingsWithValuesView.KeepWidth(_flow, control, 40 + less);
            return control;
        }

        /// <param name="skipSections">"##" sections left out, by heading.</param>
        /// <param name="heading">Turns a "##" heading's text into the heading shown.</param>
        /// <param name="underlineHeadings">Underlines the "##" headings (the Updates tab's versions).</param>
        public void Add(string markdown, IEnumerable<string> skipSections = null, Func<string, string> heading = null, bool underlineHeadings = false)
        {
            var skip = new HashSet<string>(skipSections ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            bool skipping = false;
            var paragraph = new StringBuilder();
            string marker = null; // the list item being gathered: "•" or "1."
            string pendingHeading = null; // a "##" heading, shown only once something follows it

            void ShowHeading()
            {
                if (pendingHeading == null) return;
                AddHeading(pendingHeading, GameService.Content.DefaultFont18, underlineHeadings);
                pendingHeading = null;
            }

            void Flush()
            {
                if (paragraph.Length > 0) { ShowHeading(); AddText(paragraph.ToString(), marker); }
                paragraph.Clear();
                marker = null;
            }

            foreach (string raw in markdown.Replace("\r", "").Split('\n'))
            {
                string trimmed = raw.Trim().Replace("`", "").Replace("**", "");

                if (trimmed.StartsWith("# ")) { Flush(); continue; } // the page's title
                if (trimmed.StartsWith("## "))
                {
                    Flush();
                    string title = trimmed.Substring(3).Trim();
                    skipping = skip.Contains(title);
                    // A section with nothing left to show (e.g. Credits holding only a line with a link) has no heading.
                    pendingHeading = skipping ? null : heading?.Invoke(title) ?? title;
                    continue;
                }
                if (skipping) continue;
                if (trimmed.StartsWith("### ")) { Flush(); ShowHeading(); AddHeading(trimmed.Substring(4).Trim(), GameService.Content.DefaultFont16, false); continue; }
                if (trimmed.Length == 0 || trimmed.StartsWith("|") || trimmed.Contains("](")) { Flush(); continue; }

                if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
                {
                    Flush();
                    marker = "•";
                    paragraph.Append(trimmed.Substring(2).Trim());
                    continue;
                }
                int dot = trimmed.IndexOf(". ", StringComparison.Ordinal);
                if (dot > 0 && dot <= 3 && trimmed.Substring(0, dot).All(char.IsDigit))
                {
                    Flush();
                    marker = trimmed.Substring(0, dot + 1);
                    paragraph.Append(trimmed.Substring(dot + 2).Trim());
                    continue;
                }

                // Carries on the paragraph or list item.
                if (paragraph.Length > 0) paragraph.Append(' ');
                paragraph.Append(trimmed);
            }
            Flush();
        }

        private void AddHeading(string text, BitmapFont font, bool underline)
        {
            // A little more room above a heading than between paragraphs.
            _ = new Panel { Parent = _flow, Size = new Point(1, 4) };
            Fit(new HeadingText(text, font, underline) { Parent = _flow });
        }

        /// <param name="marker">A list item's bullet or number, in a margin left of its text; null for a paragraph.</param>
        private void AddText(string text, string marker)
        {
            int indent = marker == null ? 0 : 22;
            var font = GameService.Content.DefaultFont16;
            var holder = Fit(new Panel { Parent = _flow, HeightSizingMode = SizingMode.AutoSize });
            if (marker != null)
                _ = new Label { Parent = holder, Text = marker, Font = font, Location = new Point(2, 0), AutoSizeWidth = true, AutoSizeHeight = true };
            var label = Fit(new Label { Parent = holder, Font = font, Location = new Point(indent, 0), AutoSizeHeight = true }, indent);

            // Wrapped here, not by the label's WrapText: Blish HUD's wrapping measures word by word and lets lines run
            // past the label's right edge, where they're cut off. Each whole line is measured as it will be drawn.
            int wrappedAt = -1;
            void Wrap()
            {
                if (label.Width == wrappedAt) return;
                wrappedAt = label.Width;
                label.Text = WrapLines(text, font, label.Width);
            }
            Wrap();
            label.Resized += (_, __) => Wrap();
        }

        /// <summary>Breaks <paramref name="text"/> into lines no wider than <paramref name="width"/> in <paramref name="font"/>, at spaces.</summary>
        private static string WrapLines(string text, BitmapFont font, int width)
        {
            var result = new StringBuilder();
            var line = new StringBuilder();
            foreach (string word in text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && font.MeasureString(line + " " + word).Width > width)
                {
                    result.Append(line).Append('\n');
                    line.Clear();
                }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
            }
            return result.Append(line).ToString();
        }

        /// <summary>A profile file embedded in the module's DLL, or null if it isn't there.</summary>
        public static string ReadResource(string name)
        {
            try
            {
                using (var stream = typeof(MarkdownPage).Assembly.GetManifestResourceStream(name))
                {
                    if (stream == null) return null;
                    using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
                }
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Couldn't read {name}.");
                return null;
            }
        }

        /// <summary>A heading in Colonial White, optionally with a 1 px line under the text, as wide as the text.</summary>
        private sealed class HeadingText : Control
        {
            private readonly string _text;
            private readonly BitmapFont _font;
            private readonly bool _underline;

            public HeadingText(string text, BitmapFont font, bool underline)
            {
                _text = text;
                _font = font;
                _underline = underline;
                Height = font.LineHeight + (underline ? 4 : 0);
            }

            protected override void Paint(SpriteBatch spriteBatch, Rectangle bounds)
            {
                spriteBatch.DrawStringOnCtrl(this, _text, _font, new Rectangle(0, 0, Width, _font.LineHeight), ContentService.Colors.ColonialWhite,
                    false, HorizontalAlignment.Left, VerticalAlignment.Top);
                if (_underline)
                {
                    int width = Math.Min((int)Math.Ceiling(_font.MeasureString(_text).Width), Width);
                    spriteBatch.DrawOnCtrl(this, ContentService.Textures.Pixel, new Rectangle(0, _font.LineHeight + 1, width, 1), ContentService.Colors.ColonialWhite);
                }
            }
        }
    }
}
