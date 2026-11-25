using System.IO;
namespace Pencil2.App.Common.Documents;

// Takes ownership: callers must not mutate the supplied array after construction.
internal sealed class RetainedPdf(byte[] bytes)
{
    public int Length => bytes.Length;
    public Stream Open(int offset, int count) => new Slice(bytes, offset, count);
    public Stream Open() => Open(0, Length);

    private sealed class Slice : Stream
    {
        private readonly MemoryStream inner;
        public Slice(byte[] data, int offset, int count) => inner = new MemoryStream(data, offset, count, false, false);
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) { inner.Seek(offset, origin); return inner.Position; }
        public override void Flush() => inner.Flush();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); } base.Dispose(disposing); }
    }
}


