/** The colours of the chart as a canvas takes them. `style.css` declares them for both schemes. */
export type Tone = (name: string) => string;

/** The colours of the scheme at this moment. */
export function currentTones(): Tone {
  const known = new Map<string, string>();
  return (name) => {
    let color = known.get(name);
    if (!color) {
      // The value of a variable keeps its `light-dark()`. Only a property that uses it has the colour.
      const probe = document.body.appendChild(document.createElement('i'));
      probe.style.color = `var(--chart-${name})`;
      color = getComputedStyle(probe).color;
      probe.remove();
      known.set(name, color);
    }
    return color;
  };
}
