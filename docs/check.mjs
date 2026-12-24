#!/usr/bin/env node
// Finds links to files, headings and pictures that do not exist, and pictures that no page shows: node <docs>/check.mjs
import { existsSync, readFileSync, readdirSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const docs = dirname(fileURLToPath(import.meta.url));
const root = resolve(docs, "..");
const below = (folder, kind) => !existsSync(folder) ? [] : readdirSync(folder, { withFileTypes: true }).flatMap(entry =>
  entry.name.startsWith(".") || entry.name === "node_modules" ? [] : entry.isDirectory() ? below(join(folder, entry.name), kind) : kind.test(entry.name) ? [join(folder, entry.name)] : []);
const pages = [join(root, "README.md"), join(root, "AGENTS.md"), ...below(docs, /\.md$/)].filter(existsSync);
const problems = [];
const shown = new Set();

/** What a page says outside of its examples. */
const text = page => readFileSync(page, "utf8").replace(/^ *```[\s\S]*?^ *```/gm, "").replace(/`[^`\n]*`/g, code => code.replace(/[[\]<>]/g, ""));
/** The anchors that GitHub gives the headings of a page. It numbers those that come again. */
const anchors = page => {
  const seen = new Map();
  return new Set([...text(page).matchAll(/^#+ (.+)$/gm)].map(([, title]) => {
    const anchor = title.toLowerCase().replace(/[^\p{L}\p{N}\s_-]/gu, "").trim().replace(/\s/g, "-");
    const before = seen.get(anchor) ?? 0;
    seen.set(anchor, before + 1);
    return before ? `${anchor}-${before}` : anchor;
  }));
};

for (const page of pages) {
  const content = text(page);
  const targets = [...content.matchAll(/\]\(([^)\s]+)(?:\s+"[^"]*")?\)/g), ...content.matchAll(/^\[[^\]]+\]: (\S+)/gm), ...content.matchAll(/\b(?:src|srcset|href)="([^"]+)"/g)].map(([, target]) => target);
  for (const target of targets.filter(target => !/^[a-z]+:/.test(target))) {
    const [path, anchor] = decodeURIComponent(target).split("#");
    const file = path ? resolve(dirname(page), path) : page;
    const problem = !existsSync(file) ? "does not exist" : anchor && file.endsWith(".md") && !anchors(file).has(anchor) ? "has no such heading" : null;
    if (problem) problems.push(`${relative(root, page)}: ${target} ${problem}`);
    shown.add(file);
  }
  for (const [picture] of [...content.matchAll(/<img [^>]*>/g)].filter(([picture]) => !/ alt="[^"]+"/.test(picture)).concat([...content.matchAll(/!\[\]\([^)]*\)/g)])) {
    problems.push(`${relative(root, page)}: ${picture} says nothing to somebody who cannot see it`);
  }
}
for (const picture of below(join(docs, "img"), /./)) {
  if (!shown.has(picture)) problems.push(`${relative(root, picture)} is on no page`);
}

for (const problem of problems) console.error(problem);
console.log(`${pages.length} pages, ${shown.size} files they lead to, ${problems.length} problems`);
process.exit(problems.length ? 1 : 0);
