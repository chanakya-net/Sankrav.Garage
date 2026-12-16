import { TestBed } from '@angular/core/testing';
import { NO_EXIF, parseExifTime, readExifEvidence } from './exif';
import { SAME_CAPTURE_WINDOW_MS, buildEvidence, wantsDeviceFix } from './photo-evidence';
import { PHOTO_LIMITS } from './photo-limits';
import { type DecodedImage, PhotoPipelineError, compressPhoto, fitWithin, sha256Hex, stripJpegMetadata } from './photo-pipeline';
import { PhotoProcessor, currentFix } from './photo-processor.service';
import { jpegWithExif } from './photos.testing';

const buffer = (bytes: Uint8Array) => bytes.slice().buffer;
const PUNE = { lat: [18, 31, 13.56] as [number, number, number], lon: [73, 51, 24.3] as [number, number, number] };

describe('EXIF evidence', () => {
  it('reads the shutter time with its offset and the GPS position, in either byte order', () => {
    for (const littleEndian of [false, true]) {
      const exif = readExifEvidence(
        buffer(
          jpegWithExif({
            littleEndian,
            dateTimeOriginal: '2026:12:17 09:30:15',
            offsetTimeOriginal: '+05:30',
            gps: { lat: PUNE.lat, latRef: 'N', lon: PUNE.lon, lonRef: 'E', error: 8.5 },
          }),
        ),
      );
      expect(exif.takenAt?.toISOString()).toBe('2026-12-17T04:00:15.000Z');
      expect(exif.latitude).toBeCloseTo(18.5204333, 6);
      expect(exif.longitude).toBeCloseTo(73.8567500, 6);
      expect(exif.accuracyM).toBe(8.5);
    }
  });

  it('flips the sign for south and west, and treats 0,0 as no position', () => {
    const sw = readExifEvidence(buffer(jpegWithExif({ gps: { lat: [33, 52, 4], latRef: 'S', lon: [151, 12, 26], lonRef: 'W' } })));
    expect(sw.latitude).toBeLessThan(0);
    expect(sw.longitude).toBeLessThan(0);
    const nullIsland = readExifEvidence(buffer(jpegWithExif({ gps: { lat: [0, 0, 0], latRef: 'N', lon: [0, 0, 0], lonRef: 'E' } })));
    expect(nullIsland.latitude).toBeNull();
  });

  it('gives nulls, never an error, for files without EXIF or with broken data', () => {
    expect(readExifEvidence(new ArrayBuffer(0))).toEqual(NO_EXIF);
    expect(readExifEvidence(buffer(Uint8Array.from([0xff, 0xd8, 0xff, 0xe0, 0, 4, 0, 0, 0xff, 0xd9])))).toEqual(NO_EXIF);
    const truncated = jpegWithExif({ dateTimeOriginal: '2026:12:17 09:30:15', gps: { ...PUNE, latRef: 'N', lonRef: 'E' } });
    expect(readExifEvidence(buffer(truncated.subarray(0, 40)))).toEqual(NO_EXIF);
    expect(readExifEvidence(buffer(new TextEncoder().encode('not a jpeg at all')))).toEqual(NO_EXIF);
  });

  it('reads a time without an offset as the phone local time', () => {
    expect(parseExifTime('2026:12:17 09:30:15', null)?.getTime()).toBe(new Date(2026, 11, 17, 9, 30, 15).getTime());
    expect(parseExifTime('0000:00:00 00:00:00', null)?.getTime() ?? 0).toBeLessThan(Date.UTC(2020, 0, 1));
    expect(parseExifTime('garbage', '+05:30')).toBeNull();
  });
});

describe('Photo evidence rules', () => {
  const capturedAt = new Date('2026-12-17T04:05:00Z');
  const fix = { latitude: 18.52043, longitude: 73.85675, accuracyM: 14.27 };

  it('prefers the file time and position, rounded the way the server stores them', () => {
    const evidence = buildEvidence(
      { takenAt: new Date('2026-12-17T04:04:00Z'), latitude: 18.52043339, longitude: 73.8567501, accuracyM: 3.14 },
      capturedAt,
      fix,
    );
    expect(evidence).toEqual({
      takenAt: '2026-12-17T04:04:00.000Z',
      takenAtSource: 'File',
      latitude: 18.520433,
      longitude: 73.85675,
      locationAccuracyM: 3.1,
      locationSource: 'File',
    });
  });

  it('fills in the phone clock and position when the file has none (iPhone camera in the browser)', () => {
    const evidence = buildEvidence(NO_EXIF, capturedAt, fix);
    expect(evidence.takenAtSource).toBe('Device');
    expect(evidence.takenAt).toBe(capturedAt.toISOString());
    expect(evidence.locationSource).toBe('Device');
    expect(evidence.locationAccuracyM).toBe(14.3);
  });

  it('never attaches today\'s position to an older gallery photo, and keeps a photo with no position at all', () => {
    const lastWeek = { ...NO_EXIF, takenAt: new Date(capturedAt.getTime() - SAME_CAPTURE_WINDOW_MS - 1) };
    const old = buildEvidence(lastWeek, capturedAt, fix);
    expect(old.takenAtSource).toBe('File');
    expect(old.locationSource).toBe('None');
    expect(old.latitude).toBeNull();
    expect(buildEvidence(NO_EXIF, capturedAt, null).locationSource).toBe('None');
  });

  it('ignores a camera clock that was never set', () => {
    const unset = buildEvidence({ ...NO_EXIF, takenAt: new Date('2000-01-01T00:00:00Z') }, capturedAt, null);
    expect(unset.takenAtSource).toBe('Device');
  });

  it('treats a refused or missing location permission as no position', async () => {
    const refused = { getCurrentPosition: (_ok: unknown, fail: () => void) => fail() } as unknown as Geolocation;
    expect(await currentFix(refused)).toBeNull();
    expect(await currentFix(undefined)).toBeNull();
  });
});

class FakeImage implements DecodedImage {
  closed = false;
  constructor(readonly width: number, readonly height: number) {}
  close(): void {
    this.closed = true;
  }
}

const jpeg = (size: number, withExif = false) => {
  const scan = [...new Array<number>(size).fill(0), 0xff, 0xd9];
  const body = withExif ? jpegWithExif({ dateTimeOriginal: '2026:12:17 09:30:15' }, scan) : null;
  return new Blob([body ?? new Uint8Array(size)], { type: 'image/jpeg' });
};

describe('Compression pipeline', () => {
  it('fits the long side within the limit and never enlarges', () => {
    expect(fitWithin(5712, 4284, 2560)).toEqual({ width: 2560, height: 1920 });
    expect(fitWithin(3024, 4032, 480)).toEqual({ width: 360, height: 480 });
    expect(fitWithin(800, 600, 2560)).toEqual({ width: 800, height: 600 });
  });

  it('steps quality down, then size, until the photo fits in 2 MB, and closes the decoded image', async () => {
    const image = new FakeImage(5712, 4284);
    const calls: string[] = [];
    const result = await compressPhoto(new Blob(['x']), {
      decode: async () => image,
      encodeJpeg: async (_img, width, _height, quality) => {
        calls.push(`${width}@${quality}`);
        if (width <= 480) return jpeg(50_000);
        return jpeg(width === 2048 ? 1_500_000 : 2_400_000);
      },
    });
    expect(calls).toEqual(['2560@0.82', '2560@0.72', '2560@0.62', '2048@0.72', '480@0.7']);
    expect([result.width, result.height]).toEqual([2048, 1536]);
    expect(result.photo.byteLength).toBeLessThanOrEqual(PHOTO_LIMITS.maxBytes);
    expect(result.sha256).toBe(await sha256Hex(result.photo));
    expect(image.closed).toBe(true);
  });

  it('names the reason when a photo cannot be read or cannot be made small enough', async () => {
    await expect(compressPhoto(new Blob(['x']), { decode: () => Promise.reject(new Error('heic')), encodeJpeg: async () => jpeg(1) }))
      .rejects.toEqual(new PhotoPipelineError('unreadable'));
    const image = new FakeImage(4000, 3000);
    await expect(compressPhoto(new Blob(['x']), { decode: async () => image, encodeJpeg: async () => jpeg(3_000_000) }))
      .rejects.toEqual(new PhotoPipelineError('too-large'));
    expect(image.closed).toBe(true);
    const png = { decode: async () => new FakeImage(10, 10), encodeJpeg: async () => new Blob(['x'], { type: 'image/png' }) };
    await expect(compressPhoto(new Blob(['x']), png)).rejects.toEqual(new PhotoPipelineError('unreadable'));
  });

  it('strips EXIF and IPTC blocks an encoder might write, and leaves clean files untouched', async () => {
    const dirty = jpegWithExif({ dateTimeOriginal: '2026:12:17 09:30:15', gps: { ...PUNE, latRef: 'N', lonRef: 'E' } }, [
      0xff, 0xed, 0x00, 0x04, 0x01, 0x02, 0xff, 0xda, 0x00, 0x02, 0x11, 0x22, 0xff, 0xd9,
    ]);
    const clean = stripJpegMetadata(dirty);
    expect(Array.from(clean)).toEqual([0xff, 0xd8, 0xff, 0xda, 0x00, 0x02, 0x11, 0x22, 0xff, 0xd9]);
    expect(stripJpegMetadata(clean)).toBe(clean);
    const deps = { decode: async () => new FakeImage(100, 100), encodeJpeg: async () => jpeg(10, true) };
    const result = await compressPhoto(new Blob(['x']), deps);
    expect(readExifEvidence(buffer(result.photo))).toEqual(NO_EXIF);
  });
});

describe('Photo evidence and compression edge cases', () => {
  const capturedAt = new Date('2026-12-17T04:05:00Z');
  const fix = { latitude: 18.52043, longitude: 73.85675, accuracyM: 14.27 };

  it('gives a gallery photo with no time of its own no position, but a camera photo the phone position', () => {
    expect(buildEvidence(NO_EXIF, capturedAt, fix, 'gallery').locationSource).toBe('None');
    expect(buildEvidence(NO_EXIF, capturedAt, fix, 'camera').locationSource).toBe('Device');
    expect(wantsDeviceFix(NO_EXIF, capturedAt, 'gallery')).toBe(false);
    const justNow = { ...NO_EXIF, takenAt: new Date(capturedAt.getTime() - 60_000) };
    expect(wantsDeviceFix(justNow, capturedAt, 'gallery')).toBe(true);
    const withGps = { ...justNow, latitude: 18.5, longitude: 73.8 };
    expect(wantsDeviceFix(withGps, capturedAt, 'camera')).toBe(false);
  });

  it('sends no accuracy rather than a value the server would refuse', () => {
    expect(buildEvidence(NO_EXIF, capturedAt, { ...fix, accuracyM: Number.NaN }).locationAccuracyM).toBeNull();
    expect(buildEvidence(NO_EXIF, capturedAt, { ...fix, accuracyM: -3 }).locationAccuracyM).toBe(0);
  });

  it('encodes again when a photo is over 1.8 MB, and keeps the smallest result under 2 MB if none gets there', async () => {
    const calls: string[] = [];
    const result = await compressPhoto(new Blob(['x']), {
      decode: async () => new FakeImage(5712, 4284),
      encodeJpeg: async (_img, width, _height, quality) => {
        calls.push(`${width}@${quality}`);
        if (width <= 480) return jpeg(50_000);
        return jpeg(quality === 0.82 ? 1_950_000 : 1_900_000);
      },
    });
    expect(calls.slice(0, 2)).toEqual(['2560@0.82', '2560@0.72']);
    expect(result.photo.byteLength).toBeLessThanOrEqual(PHOTO_LIMITS.maxBytes);
    expect(result.photo.byteLength).toBeLessThan(1_950_000);
  });

  it('skips fill bytes before a marker and leaves a broken segment length alone', () => {
    const filled = new Uint8Array([0xff, 0xd8, 0xff, 0xff, 0xe1, 0x00, 0x04, 0x01, 0x02, 0xff, 0xda, 0x00, 0x02, 0xff, 0xd9]);
    expect(Array.from(stripJpegMetadata(filled))).toEqual([0xff, 0xd8, 0xff, 0xda, 0x00, 0x02, 0xff, 0xd9]);
    const broken = new Uint8Array([0xff, 0xd8, 0xff, 0xe0, 0x00, 0x01, 0xff, 0xe1, 0x00, 0x02, 0xff, 0xd9]);
    expect(stripJpegMetadata(broken)).toBe(broken);
  });
});

describe('Photo location while a photo waits', () => {
  function fakeGeo() {
    let success: PositionCallback = () => undefined;
    let failure: PositionErrorCallback = () => undefined;
    const cleared: number[] = [];
    const geo = {
      watchPosition: (ok: PositionCallback, fail: PositionErrorCallback) => {
        success = ok;
        failure = fail;
        return 7;
      },
      clearWatch: (id: number) => cleared.push(id),
    } as unknown as Geolocation;
    const fix = () => success({ coords: { latitude: 18.5, longitude: 73.8, accuracy: 9 } } as GeolocationPosition);
    const refuse = () => failure({ code: 1 } as GeolocationPositionError);
    return { geo, cleared, fix, refuse };
  }

  function processor(): PhotoProcessor {
    const p = TestBed.inject(PhotoProcessor);
    const result = { photo: new Uint8Array([1]), preview: new Uint8Array([2]), width: 1, height: 1, sha256: 'x' };
    vi.spyOn(p as unknown as { compress: () => Promise<unknown> }, 'compress').mockResolvedValue({ ok: true, result, exif: NO_EXIF });
    return p;
  }

  it('saves at once without a position when location is refused while a photo waits', async () => {
    const g = fakeGeo();
    const p = processor();
    p.startLocation(g.geo);
    const pending = p.capture(new Blob(['x']));
    await new Promise((r) => setTimeout(r, 5));
    g.refuse();
    const started = Date.now();
    expect((await pending).evidence.locationSource).toBe('None');
    expect(Date.now() - started).toBeLessThan(1000);
    p.stopLocation(g.geo);
  });

  it('keeps looking when the screen closes while the first photo is still compressing', async () => {
    const g = fakeGeo();
    const p = TestBed.inject(PhotoProcessor);
    let finish!: (value: unknown) => void;
    const result = { photo: new Uint8Array([1]), preview: new Uint8Array([2]), width: 1, height: 1, sha256: 'x' };
    vi.spyOn(p as unknown as { compress: () => Promise<unknown> }, 'compress').mockReturnValue(new Promise((r) => (finish = r)));
    p.startLocation(g.geo);
    const pending = p.capture(new Blob(['x']));
    p.stopLocation(g.geo);
    expect(g.cleared).toEqual([]);
    finish({ ok: true, result, exif: NO_EXIF });
    await new Promise((r) => setTimeout(r, 5));
    g.fix();
    expect((await pending).evidence.locationSource).toBe('Device');
    expect(g.cleared).toEqual([7]);
  });

  it('keeps looking after the screen closes until the waiting photo has its position', async () => {
    const g = fakeGeo();
    const p = processor();
    p.startLocation(g.geo);
    const pending = p.capture(new Blob(['x']));
    await new Promise((r) => setTimeout(r, 5));
    p.stopLocation(g.geo);
    expect(g.cleared).toEqual([]);
    g.fix();
    expect((await pending).evidence.locationSource).toBe('Device');
    expect(g.cleared).toEqual([7]);
  });
});
