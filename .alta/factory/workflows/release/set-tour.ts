import * as run from 'run';
import * as cli from 'cli';

// Places the human-approved tour above the dotnet-releaser release notes:
// the tour, then the section on how to get the version, then the generated changelog folded under "All changes".
// A patch release without a tour keeps its generated notes unchanged.
const version = run.Inputs.version;
const tour = String(run.Outputs.notes?.tour ?? '').trim();

async function set() {
    const read = await cli.Run(`gh release view "v${version}" --json body -q .body`);
    if (read.exitCode !== 0) {
        return { port: 'fail', output: { summary: `The release v${version} could not be read: ${read.stderr.trim()}` } };
    }
    const body = read.stdout.trim();
    if (body.includes('<summary><b>All changes</b></summary>')) {
        return { port: 'set', output: { summary: `The tour is above the notes of v${version} already.` } };
    }
    const at = body.indexOf('# Changes');
    if (at < 0) {
        return { port: 'fail', output: { summary: `The notes of v${version} have no "# Changes": left unchanged.` } };
    }
    const header = body.slice(0, at).trim();
    const changes = body.slice(at + '# Changes'.length).trim();
    const notes = [
        tour,
        header,
        `<details>\n<summary><b>All changes</b></summary>\n\n${changes}\n\n</details>`,
    ].filter(part => part.length > 0).join('\n\n');

    const mark = 'FACTORY_NOTES_' + run.Id;
    if (notes.includes(mark)) {
        return { port: 'fail', output: { summary: 'The notes contain the heredoc sentinel: nothing was changed.' } };
    }
    const written = await cli.Run(
        `set -e\nfile=$(mktemp)\ncat > "$file" <<'${mark}'\n${notes}\n${mark}\ngh release edit "v${version}" --notes-file "$file"\nrm -f "$file"`
    );
    return written.exitCode === 0
        ? { port: 'set', output: { summary: `The tour is now above the notes of v${version}.`, release: written.stdout.trim() } }
        : { port: 'fail', output: { summary: `The notes of v${version} could not be written: ${written.stderr.trim()}` } };
}

export const result = tour.length === 0
    ? { port: 'none', output: { summary: `v${version} has no tour: its release keeps the generated notes.` } }
    : await set();
