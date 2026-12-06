namespace GUTDManager.Services;

internal sealed class UploadPartStream : Stream
{
	private readonly Stream _source;
	private readonly long _length;
	private long _remaining;

	public UploadPartStream(Stream source, long length)
	{
		_source = source;
		_length = length;
		_remaining = length;
	}

	public override bool CanRead => true;
	public override bool CanSeek => false;
	public override bool CanWrite => false;
	public override long Length => _length;
	public override long Position { get => _length - _remaining; set => throw new NotSupportedException(); }
	public override void Flush() { }
	public override int Read(byte[] buffer, int offset, int count)
	{
		var read = _source.Read(buffer, offset, (int)Math.Min(count, _remaining));
		_remaining -= read;
		return read;
	}
	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		var read = await _source.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken);
		_remaining -= read;
		return read;
	}
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
