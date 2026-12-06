export function multipartPartSize(size: number): number {
  return Math.max(5_000_000, Math.min(64 * 1024 * 1024, Math.ceil(size / 2)), Math.ceil(size / 10000));
}

export function validPart(size: number, partSize: number, index: number, part: { PartNumber?: number; Size?: number; ETag?: string }): boolean {
  const expectedSize = Math.min(partSize, size - (index - 1) * partSize);
  return expectedSize > 0 && part.PartNumber === index && part.Size === expectedSize && !!part.ETag;
}
