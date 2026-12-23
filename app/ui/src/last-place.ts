import { type LookedAt, placeFromQuery, placeToQuery } from './domain/coordinates';

const STORED = 'wkp.place';

/** The place somebody looked at last, so that the next visit goes on there. */
export function lastPlace(): LookedAt | null {
  try {
    return placeFromQuery(JSON.parse(localStorage.getItem(STORED)!) ?? {});
  } catch {
    // The first visit, or something else wrote there.
    return null;
  }
}

export const keepPlace = (place: LookedAt): void => localStorage.setItem(STORED, JSON.stringify(placeToQuery(place)));
