using System;
using System.Collections.Generic;

namespace OnRailed.Runtime.Assets
{
    public sealed class AtlasInputRect
    {
        public string Key { get; }
        public int Width { get; }
        public int Height { get; }

        public AtlasInputRect(string key, int width, int height)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            if (width <= 0 || height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width), "Sprite dimensions must be positive.");
            }
            Width = width;
            Height = height;
        }
    }

    public sealed class AtlasPlacement
    {
        public string Key { get; }
        public int PageIndex { get; }
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }

        public AtlasPlacement(string key, int pageIndex, int x, int y, int width, int height)
        {
            Key = key;
            PageIndex = pageIndex;
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }
    }

    public sealed class AtlasPagePlan
    {
        public int PageIndex { get; }
        public int Width { get; }
        public int Height { get; }
        public List<AtlasPlacement> Placements { get; } = new List<AtlasPlacement>();

        public AtlasPagePlan(int pageIndex, int width, int height)
        {
            PageIndex = pageIndex;
            Width = width;
            Height = height;
        }
    }

    public sealed class AtlasPackResult
    {
        public List<AtlasPagePlan> Pages { get; } = new List<AtlasPagePlan>();
        public List<string> StandaloneKeys { get; } = new List<string>();
    }

    /// <summary>
    /// Deterministic 2D shelf bin-packer for packing mod PNG sprites into runtime GPU atlases
    /// with edge padding to prevent bilinear texture bleeding.
    /// </summary>
    public static class ShelfAtlasPacker
    {
        public const int DefaultMaxAtlasSize = 2048;
        public const int DefaultPadding = 2;

        public static AtlasPackResult Pack(
            IReadOnlyList<AtlasInputRect> inputs,
            int maxAtlasSize = DefaultMaxAtlasSize,
            int padding = DefaultPadding)
        {
            if (inputs == null) throw new ArgumentNullException(nameof(inputs));
            if (maxAtlasSize < 64) throw new ArgumentOutOfRangeException(nameof(maxAtlasSize));
            if (padding < 0) padding = 0;

            var result = new AtlasPackResult();
            var packable = new List<AtlasInputRect>();

            for (int i = 0; i < inputs.Count; i++)
            {
                AtlasInputRect rect = inputs[i];
                if (rect.Width + padding * 2 > maxAtlasSize || rect.Height + padding * 2 > maxAtlasSize)
                {
                    result.StandaloneKeys.Add(rect.Key);
                }
                else
                {
                    packable.Add(rect);
                }
            }

            // Sort tallest-first, then widest-first, then key Ordinal for deterministic layout
            packable.Sort((a, b) =>
            {
                int cmp = b.Height.CompareTo(a.Height);
                if (cmp != 0) return cmp;
                cmp = b.Width.CompareTo(a.Width);
                if (cmp != 0) return cmp;
                return string.CompareOrdinal(a.Key, b.Key);
            });

            var openPages = new List<OpenPage>();
            for (int i = 0; i < packable.Count; i++)
            {
                AtlasInputRect rect = packable[i];
                int paddedW = rect.Width + padding;
                int paddedH = rect.Height + padding;

                bool placed = false;
                for (int p = 0; p < openPages.Count; p++)
                {
                    if (openPages[p].TryPlace(rect, paddedW, paddedH, padding, maxAtlasSize, out AtlasPlacement placement))
                    {
                        openPages[p].Placements.Add(placement);
                        placed = true;
                        break;
                    }
                }

                if (!placed)
                {
                    var newPage = new OpenPage(openPages.Count, padding);
                    if (!newPage.TryPlace(rect, paddedW, paddedH, padding, maxAtlasSize, out AtlasPlacement placement))
                    {
                        result.StandaloneKeys.Add(rect.Key);
                        continue;
                    }
                    newPage.Placements.Add(placement);
                    openPages.Add(newPage);
                }
            }

            for (int p = 0; p < openPages.Count; p++)
            {
                OpenPage page = openPages[p];
                int texW = NextPowerOfTwo(Math.Max(64, page.UsedWidth), maxAtlasSize);
                int texH = NextPowerOfTwo(Math.Max(64, page.UsedHeight), maxAtlasSize);
                var plan = new AtlasPagePlan(page.PageIndex, texW, texH);
                plan.Placements.AddRange(page.Placements);
                result.Pages.Add(plan);
            }

            return result;
        }

        private static int NextPowerOfTwo(int value, int max)
        {
            int pot = 64;
            while (pot < value && pot < max)
            {
                pot <<= 1;
            }
            return Math.Min(pot, max);
        }

        private sealed class OpenPage
        {
            public readonly int PageIndex;
            public readonly List<AtlasPlacement> Placements = new List<AtlasPlacement>();
            public int UsedWidth;
            public int UsedHeight;

            private readonly List<Shelf> _shelves = new List<Shelf>();
            private int _nextShelfY;

            public OpenPage(int pageIndex, int initialPadding)
            {
                PageIndex = pageIndex;
                _nextShelfY = initialPadding;
                UsedWidth = initialPadding;
                UsedHeight = initialPadding;
            }

            public bool TryPlace(
                AtlasInputRect rect,
                int paddedW,
                int paddedH,
                int padding,
                int maxAtlasSize,
                out AtlasPlacement placement)
            {
                // Try existing shelves first
                for (int i = 0; i < _shelves.Count; i++)
                {
                    Shelf s = _shelves[i];
                    if (rect.Height <= s.Height && s.CursorX + paddedW <= maxAtlasSize)
                    {
                        placement = new AtlasPlacement(rect.Key, PageIndex, s.CursorX, s.Y, rect.Width, rect.Height);
                        s.CursorX += paddedW;
                        if (s.CursorX > UsedWidth) UsedWidth = s.CursorX;
                        return true;
                    }
                }

                // Open a new shelf
                if (_nextShelfY + paddedH <= maxAtlasSize && padding + paddedW <= maxAtlasSize)
                {
                    var shelf = new Shelf(_nextShelfY, rect.Height, padding);
                    placement = new AtlasPlacement(rect.Key, PageIndex, shelf.CursorX, shelf.Y, rect.Width, rect.Height);
                    shelf.CursorX += paddedW;
                    _shelves.Add(shelf);
                    _nextShelfY += paddedH;
                    if (shelf.CursorX > UsedWidth) UsedWidth = shelf.CursorX;
                    if (_nextShelfY > UsedHeight) UsedHeight = _nextShelfY;
                    return true;
                }

                placement = null;
                return false;
            }

            private sealed class Shelf
            {
                public readonly int Y;
                public readonly int Height;
                public int CursorX;

                public Shelf(int y, int height, int startX)
                {
                    Y = y;
                    Height = height;
                    CursorX = startX;
                }
            }
        }
    }
}
