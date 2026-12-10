#nullable disable

using System.Net;
using System.Text;
using LiteDB;

namespace LiteDb.WebViewer.Debugger
{
    /// <summary>
    /// Renders an 8 KB LiteDB page as a byte map with decoded header fields and segments.
    /// Ported from LiteDB.Studio's <c>HtmlPageDump</c>: renders an HTML fragment for the in-app
    /// debugger instead of a full page for an HTTP listener. Links carry <c>data-page</c>,
    /// <c>data-list</c> and <c>data-anchor</c> attributes, and all text is HTML-encoded.
    /// </summary>
    public class HtmlPageDump
    {
        private const int BLOCK_WIDTH = 30;
        private const int BLOCKS_PER_LINE = 32;
        private const int PAGE_HEADER_SIZE = 32;
        private const int COLOR_COUNT = 2;

        /// <summary>LiteDB page types.</summary>
        public enum PageType { Empty = 0, Header = 1, Collection = 2, Index = 3, Data = 4 }

        private readonly BsonDocument _page;
        private readonly uint _pageID;
        private readonly PageType _pageType;
        private readonly byte[] _buffer;
        private readonly StringBuilder _writer = new StringBuilder();
        private readonly List<PageItem> _items = new List<PageItem>();

        /// <summary>Initializes a dump from a <c>$dump</c> document (or a document holding only <c>buffer</c>).</summary>
        /// <param name="page">Page document with a binary <c>buffer</c>.</param>
        public HtmlPageDump(BsonDocument page)
        {
            _page = page;
            _buffer = page["buffer"].AsBinary;

            if (_buffer.Length < PAGE_HEADER_SIZE)
            {
                throw new ArgumentException($"A page needs at least {PAGE_HEADER_SIZE} bytes; got {_buffer.Length}.", nameof(page));
            }

            _pageID = BitConverter.ToUInt32(_buffer, 0);
            _pageType = (PageType)_buffer[4];
            page.Remove("buffer");

            this.LoadItems();
            this.SpanCaptionItems();
        }

        private void LoadItems()
        {
            for (var i = 0; i < _buffer.Length; i++)
            {
                _items.Add(new PageItem
                {
                    Index = i,
                    Value = _buffer[i],
                    Color = -1
                });
            }
        }

        private void SpanCaptionItems()
        {
            this.SpanPageHeader();
            this.SpanSegments();

            if (_pageType == PageType.Header)
            {
                this.SpanHeaderPage();
            }
            else if (_pageType == PageType.Collection)
            {
                this.SpanCollectionPage();
            }
        }

        private void SpanPageHeader()
        {
            var h = 0;

            // some span for header
            h += this.SpanPageID(h, "PageID", false, false);
            h += this.SpanItem<byte>(h, 0, null, "PageType", null);
            h += this.SpanPageID(h, "PrevPageID", false, false);
            h += this.SpanPageID(h, "NextPageID", false, true);
            h += this.SpanItem<byte>(h, 0, null, "Slot", null);

            h += this.SpanItem(h, 3, null, "TransactionID", BitConverter.ToUInt32);
            h += this.SpanItem<byte>(h, 0, null, "IsConf", null);
            h += this.SpanItem(h, 3, null, "ColID", BitConverter.ToUInt32);

            h += this.SpanItem<byte>(h, 0, null, "Items", null);
            h += this.SpanItem(h, 1, null, "UsedBytes", BitConverter.ToUInt16);
            h += this.SpanItem(h, 1, null, "FragmentedBytes", BitConverter.ToUInt16);
            h += this.SpanItem(h, 1, null, "NextFreePo", BitConverter.ToUInt16);
            h += this.SpanItem<byte>(h, 0, null, "HghIdx", null);
            h += this.SpanItem<byte>(h, 0, null, "Reserv", null);
        }

        private void SpanSegments()
        {
            // color segments
            var highestIndex = _buffer[30];

            if (highestIndex < byte.MaxValue)
            {
                var colorIndex = 0;

                for (var i = 0; i <= highestIndex; i++)
                {
                    var posAddr = _buffer.Length - ((i + 1) * 4) + 2;
                    var lenAddr = _buffer.Length - (i + 1) * 4;

                    var position = BitConverter.ToUInt16(_buffer, posAddr);
                    var length = BitConverter.ToUInt16(_buffer, lenAddr);

                    _items[lenAddr].Span = 1;
                    _items[lenAddr].Caption = i.ToString();
                    _items[lenAddr].Text = length.ToString();

                    _items[posAddr].Span = 1;
                    _items[posAddr].Caption = i.ToString();
                    _items[posAddr].Text = position.ToString();
                    _items[posAddr].Href = "#" + i;

                    if (position != 0)
                    {
                        _items[posAddr].Color = _items[lenAddr].Color = (colorIndex++ % COLOR_COUNT);

                        _items[position].Id = i.ToString();

                        if (_pageType == PageType.Data)
                        {
                            this.SpanItem<byte>(position, 0, null, "Extend", null);
                            this.SpanPageID(position + 1, "NextBlockID", true, false);
                        }
                        else
                        {
                            this.SpanItem<byte>(position, 0, null, "Slot", null);
                            this.SpanItem<byte>(position + 1, 0, null, "Level", null);
                            this.SpanPageID(position + 2, "DataBlock", true, false);
                            this.SpanPageID(position + 7, "NextNode", true, false);

                            for (var j = 0; j < _buffer[position + 1]; j++)
                            {
                                this.SpanPageID(position + 12 + (j * 5 * 2), "Prev #" + j, true, false);
                                this.SpanPageID(position + 12 + (j * 5 * 2) + 5, "Next #" + j, true, false);
                            }

                            var p = position + 12 + (_buffer[position + 1] * 5 * 2);

                            this.SpanItem<byte>(p, 0, null, "Type", null);

                            if (_buffer[p] == 6 || _buffer[p] == 9)
                            {
                                this.SpanItem<byte>(++p, 0, null, "Len", null);
                            }

                            //TODO key??
                        }

                        for (var j = position; j < position + length; j++)
                        {
                            _items[j].Color = colorIndex - 1;
                        }
                    }
                }
            }

            // fixing zebra segment colors
            var current = 0;
            var color = 0;

            for (var i = 0; i < _buffer.Length; i++)
            {
                if (_items[i].Color != -1)
                {
                    if (_items[i].Color != current)
                    {
                        color++;
                    }

                    current = _items[i].Color;
                    _items[i].Color = color % COLOR_COUNT;
                }
            }
        }

        private void SpanHeaderPage()
        {
            var h = PAGE_HEADER_SIZE;
            var color = 0;

            h += this.SpanItem(h, 26, null, "HeaderInfo", (byte[] b, int i) => Encoding.UTF8.GetString(b, i, 27));
            h += this.SpanItem<byte>(h, 0, null, "FileVersion", null);
            h += this.SpanPageID(h, "FreeEmptyPageList", false, true);
            h += this.SpanPageID(h, "LastPageID", false, false);
            h += this.SpanItem(h, 7, null, "CreationTime", (byte[] b, int i) => new DateTime(BitConverter.ToInt64(b, i)).ToString("o"));
            h += this.SpanItem(h, 3, null, "UserVersion", BitConverter.ToInt32);
            h += this.SpanItem(h, 3, null, "LCID", BitConverter.ToInt32);
            h += this.SpanItem(h, 3, null, "SortOptions", BitConverter.ToInt32);

            var collectionPosition = 192;

            this.SpanItem(collectionPosition, 3, null, "Length", BitConverter.ToInt32);
            
            var p = collectionPosition + 4;

            while (p < collectionPosition + 4 + BitConverter.ToInt32(_buffer, collectionPosition) - 5)
            {
                var initial = p;

                p++; // dataType
                p += this.SpanCString(p, "Name");
                p += this.SpanPageID(p, "PageID", false, false);

                for (var k = initial; k < p; k++)
                {
                    _items[k].Color = (color % COLOR_COUNT);
                }

                color++;
            }
        }

        private void SpanCollectionPage()
        {
            var color = 0;

            for (var i = 0; i < 5; i++)
            {
                this.SpanPageID(PAGE_HEADER_SIZE + (i * 4), "DataPageList #" + i, false, true);
            }

            var h = 96;
            var indexes = _buffer[h];

            h += this.SpanItem<byte>(h, 0, null, "Indexes", null);

            for (var i = 0; i < indexes; i++)
            {
                var initial = h;

                h += this.SpanItem<byte>(h, 0, null, "Slot", null);
                h += this.SpanItem<byte>(h, 0, null, "Type", null);
                h += this.SpanCString(h, "Name");
                h += this.SpanCString(h, "Expr");
                h += this.SpanItem<byte>(h, 0, null, "Unique", null);
                h += this.SpanPageID(h, "Head", true, false);
                h += this.SpanPageID(h, "Tail", true, false);
                h += this.SpanItem<byte>(h, 0, null, "MaxLevel", null);
                h += this.SpanPageID(h, "IndexPageList", false, true);

                for (var k = initial; k < h; k++)
                {
                    _items[k].Color = (color % COLOR_COUNT);
                }

                color++;
            }
        }

        #region SpanItems Helper Methods

        private int SpanItem<T>(int index, int span, string href, string caption, Func<byte[], int, T> convert)
        {
            _items[index].Span = span;
            _items[index].Caption = caption;
            _items[index].Text = convert == null ? _items[index].Value.ToString() : convert(_buffer, index).ToString();
            _items[index].Href = href?.Replace("{text}", _items[index].Text);

            return span + 1;
        }

        private int SpanPageID(int index, string caption, bool pageAddress, bool pageList)
        {
            var pageID = BitConverter.ToUInt32(_buffer, index);

            _items[index].Span = 3;
            _items[index].Caption = caption;
            _items[index].Text = pageID == uint.MaxValue ? "-" : pageID.ToString();
            _items[index].Href = pageID == uint.MaxValue || index == 0 ? 
                null : 
                "/" + (pageList ? "list/" : "") + pageID + (pageAddress ? "#" + _buffer[index + 4] : "");

            if (pageAddress)
            {
                _items[index + 4].Caption = "Index";
                _items[index + 4].Text = _items[index + 4].Value == byte.MaxValue ? "-" : _items[index + 4].Value.ToString();
            }

            if (pageList)
            {
                _items[index].Target = "list";
            }

            return 4 + (pageAddress ? 1 : 0);
        }

        private int SpanCString(int index, string caption)
        {
            var p = index;

            while (_buffer[p] != 0)
            {
                p++;
            }

            var length = p - index;

            if (length > 0)
            {
                _items[index].Text = Encoding.UTF8.GetString(_buffer, index, length);
                _items[index].Span = length - 1; // include /0
                _items[index].Caption = caption;
            }

            return length + 1;
        }

        #endregion

        /// <summary>Gets the page id read from the buffer.</summary>
        public uint PageId => _pageID;

        /// <summary>Gets the page type read from the buffer.</summary>
        public PageType Type => _pageType;

        /// <summary>Gets a one-line description (origin, position, free bytes) when the page came from <c>$dump</c>.</summary>
        public string Info => _page.ContainsKey("pageID")
            ? $"Origin: {_page["_origin"].AsString} · Position: {_page["_position"].AsInt64:N0} · Free bytes: {_page["freeBytes"]}"
            : "Pasted buffer";

        /// <summary>Renders the byte map as an HTML fragment (styled by the debugger component).</summary>
        /// <returns>HTML.</returns>
        public string Render()
        {
            _writer.AppendLine("<div class='page'>");

            this.RenderRules();
            this.RenderBlocks();

            _writer.AppendLine("</div>");

            return _writer.ToString();
        }

        private void RenderRules()
        {
            _writer.AppendLine("<div class='rules'>");

            for (var i = 0; i < _items.Count; i += BLOCKS_PER_LINE)
            {
                _writer.AppendLine($"<div>{i}</div>");
            }

            _writer.AppendLine("</div>");
        }

        private void RenderBlocks()
        {
            var blocksLeft = BLOCKS_PER_LINE;

            _writer.AppendLine("<div class='blocks'>");
            _writer.AppendLine("<div class='line'>");

            for (var i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                blocksLeft = this.RenderItem(item, blocksLeft);

                i += item.Span;
            }

            _writer.AppendLine("</div>");
            _writer.AppendLine("</div>");
        }

        private int RenderItem(PageItem item, int blocksLeftInLine)
        {
            var blocksToPrint = 1 + item.Span;
            var textToPrint = string.Empty;
            var textLeft = item.Text ?? item.Value.ToString();

            while (blocksToPrint > 0)
            {
                var overflow = false;

                blocksLeftInLine--;
                blocksToPrint--;

                _writer.Append($"<a title='Offset {item.Index}'");

                if (!string.IsNullOrEmpty(item.Href))
                    _writer.Append(LinkAttributes(item.Href));

                if (item.Color >= 0)
                    _writer.Append($" class='c{item.Color}'");

                if (blocksToPrint > 0)
                {
                    var span = blocksToPrint;
                    if (blocksToPrint > blocksLeftInLine)
                    {
                        overflow = true;
                        span = blocksLeftInLine;

                        textToPrint = SliceText(ref textLeft, blocksLeftInLine, blocksToPrint);
                    }

                    _writer.Append($" style='min-width: {BLOCK_WIDTH * (span + 1) + (span * 2)}px'");

                    blocksLeftInLine -= span;
                    blocksToPrint -= span;
                }

                if (!string.IsNullOrEmpty(item.Caption))
                    _writer.Append($" st='{Encode(item.Caption)}'");

                if (!string.IsNullOrEmpty(item.Id))
                    _writer.Append($" data-seg='{Encode(item.Id)}'");

                _writer.Append(">");

                if (overflow)
                {
                    _writer.Append(Encode(textToPrint));
                    _writer.Append(" &#8594;");  // right arrow '→'
                }
                else if (textLeft != string.Empty)
                    _writer.Append(Encode(textLeft));
                else
                    _writer.Append("&#8594;");

                _writer.Append("</a>");

                if (blocksLeftInLine == 0)
                {
                    // Line break
                    _writer.AppendLine("</div><div class='line'>");
                    blocksLeftInLine = BLOCKS_PER_LINE;
                }
            }

            return blocksLeftInLine;
        }

        private string SliceText(ref string text, int blocksLeftInLine, int blocksToPrint)
        {
            var textToPrint = string.Empty;

            if (blocksLeftInLine > 1 && (blocksLeftInLine > blocksToPrint - blocksLeftInLine || blocksLeftInLine > 30))
            {
                var len = 3 * blocksLeftInLine;
                if (len >= text.Length)
                    textToPrint = text;
                else
                    textToPrint = text.Substring(0, len);
            }

            text = text.Substring(textToPrint.Length);
            return textToPrint;
        }

        private static string Encode(string text) => WebUtility.HtmlEncode(text);

        /// <summary>
        /// Converts the original hrefs (<c>#seg</c>, <c>/page</c>, <c>/page#seg</c>, <c>/list/page</c>)
        /// into data attributes handled by the debugger component.
        /// </summary>
        private static string LinkAttributes(string href)
        {
            var sb = new StringBuilder(" href='#' role='button'");

            if (href.StartsWith("#", StringComparison.Ordinal))
            {
                sb.Append($" data-anchor='{Encode(href.Substring(1))}'");
                return sb.ToString();
            }

            var path = href.TrimStart('/');
            var hash = path.IndexOf('#');
            string anchor = null;

            if (hash >= 0)
            {
                anchor = path.Substring(hash + 1);
                path = path.Substring(0, hash);
            }

            if (path.StartsWith("list/", StringComparison.Ordinal))
            {
                sb.Append($" data-list='{Encode(path.Substring(5))}'");
            }
            else
            {
                sb.Append($" data-page='{Encode(path)}'");
            }

            if (anchor != null)
            {
                sb.Append($" data-anchor='{Encode(anchor)}'");
            }

            return sb.ToString();
        }

        /// <summary>One byte of the page and how it is drawn.</summary>
        public class PageItem
        {
            public int Index { get; set; }
            public string Id { get; set; }
            public string Text { get; set; }
            public byte Value { get; set; }
            public int Span { get; set; }
            public string Caption { get; set; }
            public int Color { get; set; }
            public string Href { get; set; }
            public string Target { get; set; }
        }
    }
}
