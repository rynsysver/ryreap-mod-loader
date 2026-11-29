using System.Net;
using System.Net.Http;

namespace Ryreap.ModLoader.Tests.Mocks;

/// <summary>
/// In-memory "web server" for tests: maps exact URLs to responses and records every request.
/// No real network traffic ever happens.
/// </summary>
public sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);
    public List<HttpRequestMessage> Requests { get; } = [];

    public void Serve(string url, byte[] body, string contentType = "application/octet-stream", bool sendContentLength = true) =>
        _routes[url] = () =>
        {
            var content = sendContentLength ? (HttpContent)new ByteArrayContent(body) : new StreamContent(new MemoryStream(body));
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            if (!sendContentLength) content.Headers.ContentLength = null;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        };

    public void ServeText(string url, string text) => Serve(url, System.Text.Encoding.UTF8.GetBytes(text), "application/json");

    public void Redirect(string url, string location, HttpStatusCode status = HttpStatusCode.Found) =>
        _routes[url] = () =>
        {
            var response = new HttpResponseMessage(status);
            response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            return response;
        };

    public void Status(string url, HttpStatusCode status) => _routes[url] = () => new HttpResponseMessage(status);

    /// <summary>Serves a body that claims (or streams) a given size; counts how many bytes were actually read.</summary>
    public CountingStream ServeLarge(string url, long length, bool sendContentLength)
    {
        var stream = new CountingStream(length);
        _routes[url] = () =>
        {
            var content = new StreamContent(stream);
            content.Headers.ContentLength = sendContentLength ? length : null;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        };
        return stream;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var url = request.RequestUri!.AbsoluteUri;
        var response = _routes.TryGetValue(url, out var make) ? make() : new HttpResponseMessage(HttpStatusCode.NotFound);
        response.RequestMessage = request;
        return Task.FromResult(response);
    }
}

/// <summary>A stream of zero bytes of a given length that records how much was read.</summary>
public sealed class CountingStream(long length) : Stream
{
    public long BytesRead { get; private set; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = (int)Math.Min(count, length - BytesRead);
        if (n <= 0) return 0;
        Array.Clear(buffer, offset, n);
        BytesRead += n;
        return n;
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
