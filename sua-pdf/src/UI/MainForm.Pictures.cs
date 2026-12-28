using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using SuaPdf.Core;
using SuaPdf.Render;

namespace SuaPdf.UI
{
    /// <summary>Putting another picture in the place of one, and turning the colours of a picture.</summary>
    internal sealed partial class MainForm
    {
        private const string NewPicture = "Thay ảnh", NewColors = "Đổi góc màu";

        /// <summary>The colours of the chosen picture, once they were asked for.</summary>
        private Recoloring colors;

        /// <summary>The change in progress has only a quick picture of what the colours turned by this angle look like.</summary>
        private double? quick;

        /// <summary>The picture that was asked for its colour last, and that colour the way it was in the file.</summary>
        private Picture named;
        private int mainColor;

        private void SetUpPictures()
        {
            side.Hue.Sliding += delegate(int v) { Guard(delegate { TurnColors(v); }); };
            side.Hue.Settled += delegate { Guard(delegate { if (kind == NewColors) Settle(); }); };
            side.HueBox.Changed += delegate(double v) { Guard(delegate { TurnColors(v); }); };
            side.HueBox.Done += delegate
            {
                Guard(delegate { if (kind == NewColors) Settle(); });
                Refocus();
            };
            canvas.Drawn += delegate(int page)
            {
                if (page == Page && kind.Length == 0 && chosen.Count == 1 && IsPicture(chosen[0]) && !chosen[0].Shape.Stencil) NameColor(chosen[0].Shape);
            };
        }

        private static bool IsPicture(Layer l) { return l.Shape != null && l.Shape.Kind == ShapeKind.Image; }

        private void ReplacePicture()
        {
            Settle();
            if (chosen.Count != 1 || !IsPicture(chosen[0])) return;
            if (Locked)
            {
                TellLocked();
                return;
            }
            using (OpenFileDialog d = new OpenFileDialog { Title = "Chọn ảnh thay vào", Filter = "Ảnh (JPG, PNG, BMP, GIF, TIFF)|" + PictureFile.Kinds + "|Mọi file|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Picture p;
                try
                {
                    Cursor = Cursors.WaitCursor;
                    byte[] file = File.ReadAllBytes(d.FileName);
                    p = session.Pictures.Seen(file) ?? PictureFile.Read(file);
                }
                catch (Exception e)
                {
                    if (!Expected(e)) throw;
                    Cursor = Cursors.Default;
                    Ask.Tell(this, "Không dùng được ảnh này", Path.GetFileName(d.FileName) + "\n\n" + Explain(e));
                    return;
                }
                finally
                {
                    Cursor = Cursors.Default;
                }
                Alter(NewPicture, delegate(LineChange c) { c.Picture = p; });
                Settle();
            }
            Refocus();
        }

        // ---------------------------------------------------------------- colours

        /// <summary>Shows the chosen picture with its colours turned by an angle, counted from the colours it had in the file.</summary>
        private void TurnColors(double angle)
        {
            if (chosen.Count != 1 || !IsPicture(chosen[0])) return;
            if (kind.Length > 0 && kind != NewColors) Settle();
            if (chosen.Count != 1 || Locked)
            {
                if (Locked) TellLocked();
                return;
            }
            Picture now = session.Pictures.Of(chosen[0].Shape), first = now.Original ?? now, turned = null;
            if (colors == null || colors.Original != first) colors = new Recoloring(session, first);
            bool same = Math.Abs(angle - now.Angle) < 0.05;
            if (!same) turned = colors.Rough(angle);
            Alter(NewColors, delegate(LineChange c)
            {
                c.Picture = turned;
                c.SamePlace = !same;
            });
            quick = same ? (double?)null : angle;
            side.SetHue(angle);
            if (!same && !colors.HasColor) notice.Tell(Mood.Info, OnlyGray);
        }

        private const string OnlyGray = "Ảnh này chỉ có đen, trắng và xám nên xoay góc màu không làm thay đổi gì.";

        /// <summary>Before a change becomes final it gets the picture with all of its pixels.</summary>
        private void FinishColors()
        {
            if (quick == null) return;
            double angle = quick.Value;
            quick = null;
            Cursor before = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            change.Picture = colors.Fine(angle);
            Cursor.Current = before;
            stale = true;
        }

        /// <summary>What the panel offers for a picture.</summary>
        private SidePanel.Parts ShowPicture(ShapeItem s)
        {
            if (s.Stencil)
            {
                side.Ink.Value = s.State.Fill.Argb & 0xFFFFFF;
                return SidePanel.Parts.Picture | SidePanel.Parts.Color;
            }
            bool any = session.Pictures.MayHaveColor(s);
            side.SetHue(session.Pictures.Of(s).Angle);
            side.Hue.Enabled = side.HueBox.Enabled = any;
            side.HueNote = any ? "" : OnlyGray;
            NameColor(s);
            return SidePanel.Parts.Picture | SidePanel.Parts.Hue;
        }

        /// <summary>Lets the bar for the angle show what becomes of the main colour of a picture.</summary>
        private void NameColor(ShapeItem s)
        {
            Picture p = session.Pictures.Of(s), first = p.Original ?? p;
            if (named != first)
            {
                Size full;
                Rectangle part;
                // Right after a change the screen still shows what was there before.
                bool drawn = canvas.UpToDate(Page) && canvas.Picture(Page, out full, out part) != null;
                named = drawn ? first : null;
                mainColor = drawn ? Recoloring.Turn(MainColor(s), -p.Angle) : Red;
            }
            int main = mainColor;
            side.Hue.Shade = delegate(int v) { return Theme.FromRgb(Recoloring.Turn(main, v)); };
        }

        private const int Red = 0xE03131;

        /// <summary>The colour that someone would name when asked for the colour of a picture, from what is on the screen.</summary>
        private int MainColor(ShapeItem s)
        {
            const int Kinds = 24;
            double[] weight = new double[Kinds];
            double[,] sum = new double[Kinds, 3];
            int most = 0;
            Rectangle seen = Rectangle.Intersect(Rectangle.Round(ToRect(Quad.FromRect(s.Body, SuaPdf.Core.Matrix.Identity), Page)), canvas.Port);
            Pick(Page, seen, delegate(int x, int y, int c)
            {
                Color k = Theme.FromRgb(c);
                int strong = Math.Max(k.R, Math.Max(k.G, k.B)) - Math.Min(k.R, Math.Min(k.G, k.B));
                if (strong < 24) return;
                int i = (int)(k.GetHue() * Kinds / 360) % Kinds;
                weight[i] += strong;
                sum[i, 0] += strong * k.R;
                sum[i, 1] += strong * k.G;
                sum[i, 2] += strong * k.B;
                if (weight[i] > weight[most]) most = i;
            }, 4000);
            if (weight[most] <= 0) return Red;
            return (int)(sum[most, 0] / weight[most]) << 16 | (int)(sum[most, 1] / weight[most]) << 8 | (int)(sum[most, 2] / weight[most]);
        }
    }
}
