// Reading the QR codes of the printed documents: what each one encodes is what a patient's phone would open.
//
// The decoder is OpenCV's (python3 with `cv2`; the path of a folder holding it can be given in E2E_PYLIB). Nothing in
// the harness decodes QR codes, so a machine without OpenCV fails the tests that read one, and says so.

import { execFileSync } from 'node:child_process';
import { mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const PYLIB = process.env.E2E_PYLIB;

const DECODER = `
import sys, cv2
image = cv2.imread(sys.argv[1])
if image is None:
    sys.exit("unreadable image")
detector = cv2.QRCodeDetector()
texts = []
text, _, _ = detector.detectAndDecode(image)
if text:
    texts.append(text)
else:
    ok, decoded, _, _ = detector.detectAndDecodeMulti(image)
    if ok:
        texts.extend(t for t in decoded if t)
print("\\n".join(texts))
`;

/** The texts the QR codes in the PNG file encode (none: an empty list). */
export function decodePng(path) {
  const out = execFileSync('python3', ['-c', DECODER, path], {
    encoding: 'utf8',
    env: PYLIB ? { ...process.env, PYTHONPATH: PYLIB } : process.env,
  });
  return out.split('\n').filter(Boolean);
}

/** What the QR image of `src` (a data: URI of an SVG or PNG, as the printed pages embed it) encodes. */
export async function decodeQrImage(page, src) {
  const dir = mkdtempSync(join(tmpdir(), 'opd-qr-'));
  const side = await page.context().newPage();
  try {
    await side.setContent(
      `<body style="margin:0;background:#fff"><div style="padding:48px;background:#fff;display:inline-block">` +
        `<img id="qr" src="${src}" style="width:420px;height:420px;display:block;image-rendering:pixelated"></div></body>`,
    );
    await side.locator('#qr').evaluate((img) => img.decode());
    const file = join(dir, 'qr.png');
    writeFileSync(file, await side.locator('div').first().screenshot());
    return decodePng(file);
  } finally {
    await side.close();
  }
}

/** The QR image sources in a printed page's HTML. */
export function qrSources(html) {
  return [
    ...html.matchAll(
      /<img[^>]*class="[^"]*qr[^"]*"[^>]*src="([^"]+)"|<img[^>]*src="(data:image\/[^"]+)"[^>]*alt="[^"]*QR[^"]*"/gi,
    ),
  ].map((m) => m[1] ?? m[2]);
}

/** The QR codes on the pages of a PDF (poppler renders each page; OpenCV reads them). */
export function decodePdfQr(buffer) {
  const dir = mkdtempSync(join(tmpdir(), 'opd-pdf-'));
  const pdf = join(dir, 'doc.pdf');
  writeFileSync(pdf, buffer);
  execFileSync('pdftoppm', ['-r', '220', '-png', pdf, join(dir, 'page')]);
  const found = [];
  for (const name of execFileSync('ls', [dir], { encoding: 'utf8' })
    .split('\n')
    .filter((n) => n.endsWith('.png'))) {
    found.push(...decodePng(join(dir, name)));
  }
  return found;
}
