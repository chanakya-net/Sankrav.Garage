/** Builds JPEG headers with a hand-made EXIF block, for tests. */
export interface ExifFixture {
  readonly dateTimeOriginal?: string;
  readonly offsetTimeOriginal?: string;
  readonly gps?: { lat: [number, number, number]; latRef: 'N' | 'S'; lon: [number, number, number]; lonRef: 'E' | 'W'; error?: number };
  readonly littleEndian?: boolean;
}

interface Tag {
  readonly tag: number;
  readonly type: number;
  readonly count: number;
  readonly data: number[];
}

export function jpegWithExif(fixture: ExifFixture, rest: number[] = [0xff, 0xd9]): Uint8Array<ArrayBuffer> {
  const tiff = buildTiff(fixture);
  const length = tiff.length + 8;
  return new Uint8Array([
    0xff, 0xd8,
    0xff, 0xe1, length >> 8, length & 0xff, 0x45, 0x78, 0x69, 0x66, 0, 0,
    ...tiff,
    ...rest,
  ]);
}

function buildTiff(fixture: ExifFixture): number[] {
  const le = fixture.littleEndian ?? false;
  const u16 = (v: number) => (le ? [v & 0xff, v >> 8] : [v >> 8, v & 0xff]);
  const u32 = (v: number) => {
    const big = [v >>> 24, (v >> 16) & 0xff, (v >> 8) & 0xff, v & 0xff];
    return le ? big.reverse() : big;
  };
  const ascii = (tag: number, text: string): Tag => {
    const data = [...text].map((c) => c.charCodeAt(0)).concat(0);
    return { tag, type: 2, count: data.length, data };
  };
  const rationals = (tag: number, values: number[]): Tag => ({
    tag,
    type: 5,
    count: values.length,
    data: values.flatMap((v) => [...u32(Math.round(v * 1000)), ...u32(1000)]),
  });

  const exifTags: Tag[] = [];
  if (fixture.dateTimeOriginal) exifTags.push(ascii(0x9003, fixture.dateTimeOriginal));
  if (fixture.offsetTimeOriginal) exifTags.push(ascii(0x9011, fixture.offsetTimeOriginal));
  const gpsTags: Tag[] = [];
  if (fixture.gps) {
    gpsTags.push(ascii(1, fixture.gps.latRef), rationals(2, fixture.gps.lat), ascii(3, fixture.gps.lonRef), rationals(4, fixture.gps.lon));
    if (fixture.gps.error !== undefined) gpsTags.push(rationals(0x1f, [fixture.gps.error]));
  }

  // Layout: header(8) | IFD0 | Exif IFD | GPS IFD | data area.
  const ifdSize = (n: number) => 2 + n * 12 + 4;
  const ifd0Tags = 2;
  const exifAt = 8 + ifdSize(ifd0Tags);
  const gpsAt = exifAt + ifdSize(exifTags.length);
  let dataAt = gpsAt + ifdSize(gpsTags.length);
  const dataArea: number[] = [];

  const writeIfd = (tags: Tag[]): number[] => {
    const out = [...u16(tags.length)];
    for (const t of tags) {
      out.push(...u16(t.tag), ...u16(t.type), ...u32(t.count));
      if (t.data.length <= 4) {
        out.push(...t.data, ...new Array(4 - t.data.length).fill(0));
      } else {
        out.push(...u32(dataAt));
        dataArea.push(...t.data);
        dataAt += t.data.length;
      }
    }
    return [...out, ...u32(0)];
  };

  const ifd0 = writeIfd([
    { tag: 0x8769, type: 4, count: 1, data: u32(exifAt) },
    { tag: 0x8825, type: 4, count: 1, data: u32(gpsAt) },
  ]);
  const exifIfd = writeIfd(exifTags);
  const gpsIfd = writeIfd(gpsTags);
  return [...(le ? [0x49, 0x49] : [0x4d, 0x4d]), ...u16(42), ...u32(8), ...ifd0, ...exifIfd, ...gpsIfd, ...dataArea];
}
