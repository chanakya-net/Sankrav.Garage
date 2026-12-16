/**
 * Reads only what the job book keeps as evidence from a JPEG's EXIF block: when the photo was taken and
 * where. Camera make, model and settings are ignored. Any malformed or missing data gives nulls, never
 * an error: evidence then falls back to the phone's own clock and location (see photo-evidence.ts).
 */
export interface ExifEvidence {
  readonly takenAt: Date | null;
  readonly latitude: number | null;
  readonly longitude: number | null;
  readonly accuracyM: number | null;
}

export const NO_EXIF: ExifEvidence = { takenAt: null, latitude: null, longitude: null, accuracyM: null };

/** EXIF sits near the start; reading more than this never finds it. */
export const EXIF_SCAN_BYTES = 256 * 1024;

const TAG_EXIF_IFD = 0x8769;
const TAG_GPS_IFD = 0x8825;
const TAG_DATE_TIME = 0x0132;
const TAG_DATE_TIME_ORIGINAL = 0x9003;
const TAG_OFFSET_TIME_ORIGINAL = 0x9011;
const TAG_GPS_LAT_REF = 0x01;
const TAG_GPS_LAT = 0x02;
const TAG_GPS_LON_REF = 0x03;
const TAG_GPS_LON = 0x04;
const TAG_GPS_H_ERROR = 0x1f;
const MAX_ENTRIES = 512;

type Entries = Map<number, { type: number; count: number; valueOffset: number }>;

class TiffReader {
  constructor(
    private readonly view: DataView,
    private readonly start: number,
    private readonly little: boolean,
  ) {}

  u16(at: number): number {
    return this.view.getUint16(this.start + at, this.little);
  }

  u32(at: number): number {
    return this.view.getUint32(this.start + at, this.little);
  }

  inRange(at: number, length: number): boolean {
    return at >= 0 && this.start + at + length <= this.view.byteLength;
  }

  entries(ifdOffset: number): Entries {
    const map: Entries = new Map();
    if (!this.inRange(ifdOffset, 2)) {
      return map;
    }
    const count = Math.min(this.u16(ifdOffset), MAX_ENTRIES);
    for (let i = 0; i < count; i++) {
      const at = ifdOffset + 2 + i * 12;
      if (!this.inRange(at, 12)) {
        break;
      }
      map.set(this.u16(at), { type: this.u16(at + 2), count: this.u32(at + 4), valueOffset: at + 8 });
    }
    return map;
  }

  ascii(entries: Entries, tag: number): string | null {
    const entry = entries.get(tag);
    if (!entry || entry.type !== 2 || entry.count === 0 || entry.count > 64) {
      return null;
    }
    const at = entry.count <= 4 ? entry.valueOffset : this.u32(entry.valueOffset);
    if (!this.inRange(at, entry.count)) {
      return null;
    }
    let text = '';
    for (let i = 0; i < entry.count; i++) {
      const code = this.view.getUint8(this.start + at + i);
      if (code === 0) {
        break;
      }
      text += String.fromCharCode(code);
    }
    return text.trim() || null;
  }

  pointer(entries: Entries, tag: number): number | null {
    const entry = entries.get(tag);
    if (!entry || (entry.type !== 4 && entry.type !== 13) || entry.count !== 1) {
      return null;
    }
    return this.u32(entry.valueOffset);
  }

  rationals(entries: Entries, tag: number, expected: number): number[] | null {
    const entry = entries.get(tag);
    if (!entry || entry.type !== 5 || entry.count !== expected) {
      return null;
    }
    const at = this.u32(entry.valueOffset);
    if (!this.inRange(at, expected * 8)) {
      return null;
    }
    const values: number[] = [];
    for (let i = 0; i < expected; i++) {
      const denominator = this.u32(at + i * 8 + 4);
      if (denominator === 0) {
        return null;
      }
      values.push(this.u32(at + i * 8) / denominator);
    }
    return values;
  }
}

export function readExifEvidence(buffer: ArrayBuffer): ExifEvidence {
  try {
    const reader = findTiff(new DataView(buffer));
    if (!reader) {
      return NO_EXIF;
    }
    const ifd0 = reader.entries(reader.u32(4));
    const exifIfd = reader.pointer(ifd0, TAG_EXIF_IFD);
    const exif = exifIfd === null ? new Map() : reader.entries(exifIfd);
    const gpsIfd = reader.pointer(ifd0, TAG_GPS_IFD);
    const gps = gpsIfd === null ? null : reader.entries(gpsIfd);
    const location = gps ? readLocation(reader, gps) : null;
    return {
      takenAt: parseExifTime(
        reader.ascii(exif, TAG_DATE_TIME_ORIGINAL) ?? reader.ascii(ifd0, TAG_DATE_TIME),
        reader.ascii(exif, TAG_OFFSET_TIME_ORIGINAL),
      ),
      latitude: location?.latitude ?? null,
      longitude: location?.longitude ?? null,
      accuracyM: location?.accuracyM ?? null,
    };
  } catch {
    return NO_EXIF;
  }
}

function findTiff(view: DataView): TiffReader | null {
  if (view.byteLength < 4 || view.getUint16(0) !== 0xffd8) {
    return null;
  }
  let at = 2;
  while (at + 4 <= view.byteLength) {
    if (view.getUint8(at) !== 0xff) {
      return null;
    }
    const marker = view.getUint8(at + 1);
    if (marker === 0xff) {
      at++;
      continue;
    }
    if (marker === 0xda || marker === 0xd9) {
      return null;
    }
    const length = view.getUint16(at + 2);
    if (length < 2) {
      return null;
    }
    if (marker === 0xe1 && length >= 16 && isExifHeader(view, at + 4)) {
      return tiffAt(view, at + 10);
    }
    at += 2 + length;
  }
  return null;
}

function isExifHeader(view: DataView, at: number): boolean {
  return view.getUint32(at) === 0x45786966 && view.getUint16(at + 4) === 0;
}

function tiffAt(view: DataView, start: number): TiffReader | null {
  const order = view.getUint16(start);
  if (order !== 0x4949 && order !== 0x4d4d) {
    return null;
  }
  const reader = new TiffReader(view, start, order === 0x4949);
  return reader.u16(2) === 42 ? reader : null;
}

function readLocation(
  reader: TiffReader,
  gps: Entries,
): { latitude: number; longitude: number; accuracyM: number | null } | null {
  const latitude = signedDegrees(reader, gps, TAG_GPS_LAT, TAG_GPS_LAT_REF, 'S');
  const longitude = signedDegrees(reader, gps, TAG_GPS_LON, TAG_GPS_LON_REF, 'W');
  if (latitude === null || longitude === null || !isPlausible(latitude, longitude)) {
    return null;
  }
  const error = reader.rationals(gps, TAG_GPS_H_ERROR, 1)?.[0] ?? null;
  return { latitude, longitude, accuracyM: error !== null && error >= 0 && error <= 100_000 ? error : null };
}

function signedDegrees(reader: TiffReader, gps: Entries, tag: number, refTag: number, negative: 'S' | 'W'): number | null {
  const parts = reader.rationals(gps, tag, 3);
  const ref = reader.ascii(gps, refTag);
  const positive = negative === 'S' ? 'N' : 'E';
  if (!parts || (ref !== positive && ref !== negative)) {
    return null;
  }
  return toDegrees(parts) * (ref === negative ? -1 : 1);
}

/** 0,0 is what a phone writes when it has no fix. */
function isPlausible(latitude: number, longitude: number): boolean {
  return Math.abs(latitude) <= 90 && Math.abs(longitude) <= 180 && !(latitude === 0 && longitude === 0);
}

function toDegrees([degrees, minutes, seconds]: number[]): number {
  return degrees + minutes / 60 + seconds / 3600;
}

/** "2026:12:17 09:30:15" with an optional "+05:30". Without an offset it is the phone's local time. */
export function parseExifTime(value: string | null, offset: string | null): Date | null {
  const match = /^(\d{4}):(\d{2}):(\d{2})[ T](\d{2}):(\d{2}):(\d{2})/.exec(value ?? '');
  if (!match) {
    return null;
  }
  const [, y, mo, d, h, mi, s] = match;
  const zone = /^[+-]\d{2}:\d{2}$/.test(offset ?? '') ? offset : null;
  const date = zone
    ? new Date(`${y}-${mo}-${d}T${h}:${mi}:${s}${zone}`)
    : new Date(Number(y), Number(mo) - 1, Number(d), Number(h), Number(mi), Number(s));
  return Number.isNaN(date.getTime()) ? null : date;
}
