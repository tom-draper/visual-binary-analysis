using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace visual_binary_analysis.Pages
{
    public partial class Upload : IAsyncDisposable
    {
        private const long MaxFileSize = 1024L * 1024L * 1024L;
        private const int ReadChunkSize = 8 * 1024 * 1024;
        private const int MaxPageButtons = 50;
        private const int PageButtonRadius = 10;

        private static readonly (TextEncoding Encoding, string Label)[] Encodings =
        [
            (TextEncoding.UTF8, "UTF-8"),
            (TextEncoding.UTF32, "UTF-32"),
            (TextEncoding.Unicode, "Unicode"),
            (TextEncoding.ASCII, "ASCII"),
        ];

        // Built once, so rendering a page does not allocate thousands of identical strings.
        private static readonly string[] HexText = BuildTable(256, i => i.ToString("X2"));
        private static readonly string[] HexStyles = BuildTable(256, i => $"opacity: var(--byte-{i >> 4:X})");
        private static readonly string[] HexIds = BuildTable(FileData.PageSize, i => $"hex-{i}");
        private static readonly string[] TextIds = BuildTable(FileData.PageSize, i => $"text-{i}");
        private static readonly string[] MapIds = BuildTable(FileData.PageSize, i => $"byte-{i}");

        private ElementReference fileDropContainer;
        private ElementReference viewContainer;
        private InputFile? inputFile;

        private IJSObjectReference? fileInput;
        private IJSObjectReference? byteView;

        private FileData? fileData;
        private TextEncoding textEncoding = TextEncoding.UTF8;
        private string? ErrorMessage;
        private string? loadingFile;
        private CancellationTokenSource? loading;

        private int pageIndex;
        private int pageStart;
        private byte[] pageBytes = [];
        private string[] pageText = [];

        private string? searchText;
        private string? searchStatus;
        private string? matchedText;
        private int matchStart = -1;
        private int matchLength;
        private bool scrollToMatch;

        private static string[] BuildTable(int length, Func<int, string> value)
        {
            return Enumerable.Range(0, length).Select(value).ToArray();
        }

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
            {
                fileInput = await Initialize("./js/fileInput.js", "initializeFileInput", fileDropContainer, inputFile?.Element);
                byteView = await Initialize("./js/byteView.js", "initializeByteView", viewContainer);
                StateHasChanged();
            }

            if (scrollToMatch && byteView != null)
            {
                scrollToMatch = false;
                await byteView.InvokeVoidAsync("scrollTo", matchStart - pageStart);
            }
        }

        private async Task<IJSObjectReference> Initialize(string path, string function, params object?[] args)
        {
            await using var module = await JSRuntime.InvokeAsync<IJSObjectReference>("import", path);
            return await module.InvokeAsync<IJSObjectReference>(function, args);
        }

        private async Task OnChange(InputFileChangeEventArgs e)
        {
            // The file picker reports a change with no files when it is cancelled.
            if (e.FileCount == 0)
                return;

            loading?.Cancel();
            using CancellationTokenSource cancellation = new();
            loading = cancellation;

            IBrowserFile file = e.GetMultipleFiles(e.FileCount)[0];
            ErrorMessage = null;
            loadingFile = null;
            try
            {
                if (file.Size > MaxFileSize)
                {
                    ErrorMessage = $"{file.Name} is too large. The limit is {MaxFileSize >> 30} GB.";
                    return;
                }

                loadingFile = file.Name;
                // Release the previous file first, as the browser caps total memory.
                CloseFile();
                StateHasChanged();

                byte[] bytes = await ReadFile((int)file.Size, cancellation.Token);

                if (bytes.Length == 0)
                {
                    ErrorMessage = $"{file.Name} is empty.";
                    return;
                }
                fileData = new FileData(bytes);
                ShowPage(0);
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                // A newer file replaced this one.
            }
            catch (OutOfMemoryException)
            {
                ErrorMessage = $"Not enough memory to open {file.Name}.";
            }
            catch (Exception ex) when (ex is IOException or JSException)
            {
                ErrorMessage = $"Could not read {file.Name}.";
            }
            finally
            {
                if (loading == cancellation)
                {
                    loading = null;
                    loadingFile = null;
                }
            }
        }

        // Reads large chunks directly, which is much faster than IBrowserFile.OpenReadStream.
        private async Task<byte[]> ReadFile(int size, CancellationToken cancellationToken)
        {
            byte[] bytes = new byte[size];
            for (int offset = 0; offset < size;)
            {
                byte[] chunk = await fileInput!.InvokeAsync<byte[]>("read", cancellationToken, offset, Math.Min(ReadChunkSize, size - offset));
                cancellationToken.ThrowIfCancellationRequested();
                if (chunk.Length == 0)
                    throw new EndOfStreamException();
                chunk.CopyTo(bytes, offset);
                offset += chunk.Length;
            }
            return bytes;
        }

        private void CloseFile()
        {
            fileData = null;
            pageBytes = [];
            pageText = [];
            searchText = null;
            ClearSearch();
        }

        private void ShowPage(int page)
        {
            if (fileData == null)
                return;
            pageIndex = page;
            pageStart = page * FileData.PageSize;
            pageBytes = fileData.PageBytes(page).ToArray();
            pageText = fileData.PageText(page, textEncoding);
        }

        private void OnPageInput(ChangeEventArgs e)
        {
            if (fileData != null && int.TryParse(e.Value?.ToString(), out int page))
                ShowPage(Math.Clamp(page, 1, fileData.PageCount) - 1);
        }

        private void SetTextEncoding(TextEncoding encoding)
        {
            textEncoding = encoding;
            ClearSearch();
            ShowPage(pageIndex);
        }

        /// <summary>The first and last pages, plus those around the current page.</summary>
        private IEnumerable<int> VisiblePages()
        {
            int count = fileData?.PageCount ?? 0;
            if (count <= MaxPageButtons)
                return Enumerable.Range(0, count);

            int first = Math.Max(0, pageIndex - PageButtonRadius);
            int last = Math.Min(count - 1, pageIndex + PageButtonRadius);
            return Enumerable.Range(first, last - first + 1).Prepend(0).Append(count - 1).Distinct();
        }

        private string TextClass(int position)
        {
            if (matchStart == -1 || position < matchStart || position >= matchStart + matchLength)
                return "text-byte";
            bool start = position == matchStart;
            bool end = position == matchStart + matchLength - 1;
            return (start, end) switch
            {
                (true, true) => "text-byte highlight-start highlight-end",
                (true, false) => "text-byte highlight-start",
                (false, true) => "text-byte highlight-end",
                _ => "text-byte highlight",
            };
        }

        private string MapCellClass(int index)
        {
            string value = pageBytes[index] switch
            {
                0x00 => "byte-map-cell zero",
                < 0x20 => "byte-map-cell low",
                < 0x80 => "byte-map-cell ascii",
                < 0xFF => "byte-map-cell high",
                _ => "byte-map-cell max",
            };

            int last = pageBytes.Length - 1;
            if (index == 0)
                value += " byte-map-cell-first";
            if (index == Math.Min(15, last))
                value += " byte-map-cell-top-right";
            if (index == last - last % 16)
                value += " byte-map-cell-bottom-left";
            if (index == last)
                value += " byte-map-cell-bottom-right";
            return value;
        }

        private void ClearSearch()
        {
            matchStart = -1;
            matchLength = 0;
            scrollToMatch = false;
            matchedText = null;
            searchStatus = null;
        }

        /// <summary>Shows the next match, wrapping around at the end of the file.</summary>
        private void Search()
        {
            int from = matchStart != -1 && matchedText == searchText ? matchStart + 1 : 0;
            ClearSearch();
            if (fileData == null || string.IsNullOrEmpty(searchText))
                return;

            byte[]? pattern = FileData.Encode(searchText, textEncoding);
            int match = -1;
            if (pattern != null)
            {
                match = fileData.IndexOf(pattern, from, textEncoding);
                if (match == -1 && from > 0)
                    match = fileData.IndexOf(pattern, 0, textEncoding);
            }

            if (match == -1)
            {
                searchStatus = "No matches";
                return;
            }

            matchStart = match;
            matchLength = pattern!.Length;
            matchedText = searchText;
            scrollToMatch = true;
            if (match / FileData.PageSize != pageIndex)
                ShowPage(match / FileData.PageSize);
        }

        public async ValueTask DisposeAsync()
        {
            loading?.Cancel();
            foreach (IJSObjectReference? reference in new[] { fileInput, byteView })
            {
                if (reference == null)
                    continue;
                await reference.InvokeVoidAsync("dispose");
                await reference.DisposeAsync();
            }
        }
    }
}
