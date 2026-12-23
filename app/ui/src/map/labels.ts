import type { Tone } from './tones';

export const RATIO = 2;
const FACE = '620 13px "Hanken Grotesk Variable"';
const HEIGHT = 22;

/** Draws a name in the typeface of the page, so that the map needs no letters from elsewhere. */
export async function drawLabel(words: string, tone: Tone): Promise<ImageData> {
  await document.fonts.load(FACE, words).catch(() => []);
  const canvas = document.createElement('canvas');
  const pen = canvas.getContext('2d')!;
  pen.font = FACE;
  [canvas.width, canvas.height] = [(Math.ceil(pen.measureText(words).width) + 6) * RATIO, HEIGHT * RATIO];
  // A canvas forgets everything when its size changes.
  pen.scale(RATIO, RATIO);
  pen.font = FACE;
  pen.textBaseline = 'middle';
  pen.lineJoin = 'round';
  pen.lineWidth = 4;
  pen.strokeStyle = tone('halo');
  pen.strokeText(words, 3, HEIGHT / 2);
  pen.fillStyle = tone('ink');
  pen.fillText(words, 3, HEIGHT / 2);
  return pen.getImageData(0, 0, canvas.width, canvas.height);
}
