using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using NoCap.Editor;

namespace NoCap
{
    // The full colour picker: hex parsing, HSV/HSL round trips, fields following the colour and saved colours.
    internal static partial class SelfTest
    {
        private static void TestColourPicker()
        {
            Color c;
            Check(ColourPicker.TryParseHex("#F80", out c) && c == Color.FromArgb(255, 0xFF, 0x88, 0x00), "#F80 reads as #FF8800");
            Check(ColourPicker.TryParseHex("#1765C5", out c) && c == Color.FromArgb(255, 0x17, 0x65, 0xC5), "#1765C5 reads as an opaque colour");
            Check(ColourPicker.TryParseHex("801765c5", out c) && c == Color.FromArgb(0x80, 0x17, 0x65, 0xC5), "#AARRGGBB keeps its alpha, with or without # and in lower case");
            Check(new[] { "", "   ", "#", "#12", "#12345", "#GG0000", "red", "#1234567", "#123456789", null }.All(s => !ColourPicker.TryParseHex(s, out c)), "junk colour codes are rejected");

            var samples = new[]
            {
                Colors.Black, Colors.White, Color.FromRgb(128, 128, 128), Color.FromRgb(255, 0, 0), Color.FromRgb(0, 255, 0), Color.FromRgb(0, 0, 255),
                Color.FromRgb(0x17, 0x65, 0xC5), Color.FromRgb(250, 200, 10), Color.FromRgb(1, 2, 3), Color.FromArgb(0x60, 200, 40, 180), Color.FromRgb(255, 0, 254),
            };
            Func<Color, Color, bool> close = (a, b) => a.A == b.A && Math.Abs(a.R - b.R) <= 1 && Math.Abs(a.G - b.G) <= 1 && Math.Abs(a.B - b.B) <= 1;
            var badHsv = new List<string>();
            var badHsl = new List<string>();
            foreach (var s in samples)
            {
                double h, sat, v, l;
                ColourPicker.RgbToHsv(s, out h, out sat, out v);
                var back = ColourPicker.HsvToRgb(h, sat, v, s.A);
                if (!close(s, back) || h < 0 || h >= 360 || sat < 0 || sat > 1 || v < 0 || v > 1) badHsv.Add(ImageOps.Hex(s) + "->" + ImageOps.Hex(back));
                ColourPicker.RgbToHsl(s, out h, out sat, out l);
                back = ColourPicker.HslToRgb(h, sat, l, s.A);
                if (!close(s, back) || h < 0 || h >= 360 || sat < 0 || sat > 1 || l < 0 || l > 1) badHsl.Add(ImageOps.Hex(s) + "->" + ImageOps.Hex(back));
            }
            Check(badHsv.Count == 0, "RGB -> HSV -> RGB round-trips " + samples.Length + " colours within 1 a channel" + (badHsv.Count > 0 ? " (" + string.Join(", ", badHsv) + ")" : ""));
            Check(badHsl.Count == 0, "RGB -> HSL -> RGB round-trips " + samples.Length + " colours within 1 a channel" + (badHsl.Count > 0 ? " (" + string.Join(", ", badHsl) + ")" : ""));
            double hue, s1, v1;
            ColourPicker.RgbToHsv(Color.FromRgb(0, 255, 0), out hue, out s1, out v1);
            Check(Math.Abs(hue - 120) < 0.01 && s1 == 1 && v1 == 1, "pure green is hue 120, full saturation and brightness");

            // the control itself
            var saved = new List<string>();
            int changes = 0;
            var picker = new ColourPicker(Colors.Red, saved, () => changes++);
            Pump();
            Check(picker.HexText == "#FF0000" && picker.OriginalColour == Colors.Red, "a new picker shows its starting colour's code (" + picker.HexText + ")");
            int fired = 0;
            picker.ColourChanged += x => fired++;
            picker.Colour = Color.FromRgb(0x12, 0x34, 0x56);
            Pump();
            Check(picker.HexText == "#123456", "setting Colour updates the hex field (" + picker.HexText + ")");
            picker.Colour = Color.FromArgb(0x80, 0x12, 0x34, 0x56);
            Check(picker.HexText == "#80123456", "a translucent colour shows as #AARRGGBB (" + picker.HexText + ")");
            picker.Colour = Color.FromRgb(0x12, 0x34, 0x56);

            picker.HexBox.Text = "#00FF00";
            Check(picker.Colour == Color.FromRgb(0, 255, 0) && fired >= 1 && picker.HintText == "", "typing a code in the hex field changes the colour and raises ColourChanged");
            picker.HexBox.Text = "not a colour";
            Check(picker.Colour == Color.FromRgb(0, 255, 0) && picker.HintText.Length > 0, "a bad code shows a hint and leaves the colour alone (" + picker.HintText + ")");
            picker.Colour = Color.FromRgb(0x12, 0x34, 0x56);
            Check(picker.HintText == "", "setting Colour clears the hint");

            Check(picker.SaveCurrent() && saved.Count == 1 && saved[0] == "#123456" && changes == 1, "+ Save adds the colour and tells the owner");
            Check(!picker.SaveCurrent() && saved.Count == 1 && changes == 1, "saving the same colour again adds nothing");
            for (int i = 1; saved.Count < ColourPicker.MaxSaved; i++)
            {
                picker.Colour = Color.FromRgb((byte)(i * 9), 0x40, 0x80);
                picker.SaveCurrent();
            }
            int before = changes;
            picker.Colour = Color.FromRgb(0xAB, 0xCD, 0xEF);
            Check(saved.Count == ColourPicker.MaxSaved && !picker.SaveCurrent() && saved.Count == ColourPicker.MaxSaved && changes == before, "saved colours stop at " + ColourPicker.MaxSaved);
            string second = saved[1];
            Check(picker.MoveSaved(1, -1) && saved[0] == second && changes == before + 1, "Move left moves a saved colour and tells the owner");
            Check(!picker.MoveSaved(0, -1), "the first saved colour can't move further left");
            Check(picker.RemoveSaved(0) && saved.Count == ColourPicker.MaxSaved - 1 && !saved.Contains(second) && changes == before + 2, "Remove takes a saved colour out and tells the owner");
            Check(picker.SaveCurrent() && saved.Last() == "#ABCDEF", "with room again, the newest saved colour goes last");
        }
    }
}
