import { multipartPartSize, validPart } from "./multipart.ts";
import { S3Client, UploadPartCommand } from "npm:@aws-sdk/client-s3@3";
import { getSignedUrl } from "npm:@aws-sdk/s3-request-presigner@3";

Deno.test("multipart sizing supports just over 50 MiB, over 5 GiB and 10 TB", () => {
  for (const size of [50 * 1024 * 1024 + 1, 5 * 1024 ** 3 + 1, 10_000_000_000_000]) {
    const partSize = multipartPartSize(size);
    const parts = Math.ceil(size / partSize);
    if (partSize < 5_000_000 || partSize > 5 * 1024 ** 3 || parts < 2 || parts > 10000)
      throw new Error(`Invalid part sizing for ${size}: ${partSize}, ${parts}`);
    const lastSize = size - (parts - 1) * partSize;
    if (!validPart(size, partSize, parts, { PartNumber: parts, Size: lastSize, ETag: '"etag"' }))
      throw new Error("Valid last part was rejected");
  }
});

Deno.test("multipart completion rejects missing, misordered and oversized parts", () => {
  const size = 100_000_001;
  const partSize = 50_000_000;
  for (const part of [
    { PartNumber: 2, Size: partSize, ETag: "tag" },
    { PartNumber: 1, Size: partSize + 1, ETag: "tag" },
    { PartNumber: 1, Size: partSize },
  ]) {
    if (validPart(size, partSize, 1, part)) throw new Error("Invalid part was accepted");
  }
});

Deno.test("signed multipart URLs do not require browser-set checksum headers", async () => {
  const client = new S3Client({
    endpoint: "https://s3.us-west-004.backblazeb2.com",
    region: "us-west-004",
    forcePathStyle: true,
    credentials: { accessKeyId: "example", secretAccessKey: "example" },
    requestChecksumCalculation: "WHEN_REQUIRED",
  });
  const url = new URL(await getSignedUrl(client, new UploadPartCommand({
    Bucket: "test", Key: "test", UploadId: "test", PartNumber: 1, ContentLength: 5_000_000,
  })));
  const signedHeaders = url.searchParams.get("X-Amz-SignedHeaders");
  if (signedHeaders !== "content-length;host" && signedHeaders !== "host")
    throw new Error(`Unexpected signed headers: ${signedHeaders}`);
  if (url.searchParams.has("x-amz-sdk-checksum-algorithm"))
    throw new Error("Multipart URL unexpectedly requires a checksum");
});
