using System;
using System.Linq;
using NoCap.Capture;

const int width = 48;
const int height = 60;
const int offset = 20;

var stitcher = new ScrollStitcher(width, height, new StitchOptions
{
    AppendWithoutOverlap = false
});

stitcher.Add(Frame(0, height));
var next = stitcher.Add(Frame(offset, height));
if (next.Rejected || next.Shift != offset)
    throw new InvalidOperationException($"Expected shift {offset}, got {next.Shift}: {next.Detail}");

var unrelated = stitcher.Add(Frame(1000, height));
if (!unrelated.Rejected)
    throw new InvalidOperationException("The stitcher accepted a frame without overlap.");

var result = stitcher.Finish();
if (result.Width != width || result.Height != height + offset ||
    !result.Pixels.SequenceEqual(Frame(0, height + offset)))
    throw new InvalidOperationException("The stitched pixels differ from the source image.");

Console.WriteLine("Scrolling capture portability check passed.");

int[] Frame(int firstRow, int rows)
{
    var pixels = new int[width * rows];
    for (int i = 0; i < pixels.Length; i++)
    {
        uint seed = (uint)(firstRow * width + i);
        uint color = unchecked((seed ^ 0x9E3779B9u) * 0x85EBCA6Bu);
        pixels[i] = unchecked((int)(0xFF000000u | (color >> 8)));
    }

    return pixels;
}
