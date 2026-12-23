/** The first letters of up to two parts of the name of a person. */
export const initials = (name: string): string => name.split(/[\s.@_-]+/).filter(Boolean).slice(0, 2).map((part) => [...part][0]!.toUpperCase()).join('');

/** Many sources write the names of stations in capitals only. */
export const readable = (name: string): string =>
  name === name.toUpperCase() && /\p{L}{2}/u.test(name) ? name.replace(/\p{L}+/gu, (word) => word.charAt(0) + word.slice(1).toLowerCase()) : name;
