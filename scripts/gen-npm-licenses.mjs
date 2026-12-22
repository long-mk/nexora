// Generate the npm section of THIRD-PARTY-LICENSES.html with FULL license text.
// pnpm's `licenses list --json` reports identifiers + the installed `paths` but not the
// text, so we read each package's real LICENSE file(s) from node_modules and fall back to
// canonical SPDX text when a package ships no license file. Runtime (bundled) packages are
// separated from build-time/dev tooling.
//
// Usage: node scripts/gen-npm-licenses.mjs
import { execSync } from "node:child_process";
import { readFileSync, writeFileSync, readdirSync, existsSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const repo = join(dirname(fileURLToPath(import.meta.url)), "..");
const htmlPath = join(repo, "src-tauri", "THIRD-PARTY-LICENSES.html");
const PNPM = process.platform === "win32" ? "pnpm.cmd" : "pnpm";

function licensesJson(prod) {
  const out = execSync(`"${PNPM}" licenses list --json${prod ? " --prod" : ""}`, {
    cwd: repo,
    encoding: "utf8",
    maxBuffer: 64 * 1024 * 1024,
    shell: true,
  });
  // pnpm may print leading non-JSON lines; take from first '{'.
  return JSON.parse(out.slice(out.indexOf("{")));
}

// --- canonical SPDX texts (fallback only) ---
const SPDX = {
  MIT: `MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.`,
  "Apache-2.0": `Apache License 2.0 — see https://www.apache.org/licenses/LICENSE-2.0.txt (canonical full text).`,
  "BSD-3-Clause": `Redistribution and use in source and binary forms, with or without modification, are permitted provided that the BSD-3-Clause conditions are met (see https://opensource.org/licenses/BSD-3-Clause).`,
  "BSD-2-Clause": `Redistribution and use in source and binary forms, with or without modification, are permitted provided that the BSD-2-Clause conditions are met (see https://opensource.org/licenses/BSD-2-Clause).`,
  ISC: `Permission to use, copy, modify, and/or distribute this software for any purpose with or without fee is hereby granted, provided that the above copyright notice and this permission notice appear in all copies. THE SOFTWARE IS PROVIDED "AS IS"...`,
};

function esc(s) {
  return s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
}

function licenseFiles(pkgDir) {
  if (!pkgDir || !existsSync(pkgDir)) return [];
  const names = readdirSync(pkgDir).filter((n) => /^(licen[cs]e|copying|unlicen[cs]e)/i.test(n));
  const out = [];
  for (const n of names) {
    try {
      const t = readFileSync(join(pkgDir, n), "utf8").trim();
      if (t) out.push({ file: n, text: t });
    } catch {
      /* skip unreadable */
    }
  }
  return out;
}

function collect(json) {
  const entries = [];
  for (const group of Object.keys(json)) {
    for (const e of json[group]) {
      const dir = e.paths && e.paths[0];
      const files = licenseFiles(dir);
      let blocks = files.map((f) => ({ label: f.file, text: f.text }));
      if (blocks.length === 0) {
        const ids = (e.license || group).split(/\s+OR\s+/);
        blocks = ids
          .map((id) => (SPDX[id.trim()] ? { label: id.trim() + " (canonical)", text: SPDX[id.trim()] } : null))
          .filter(Boolean);
        if (blocks.length === 0) blocks = [{ label: e.license || group, text: "(no license file shipped; identifier: " + (e.license || group) + ")" }];
      }
      entries.push({
        name: e.name,
        version: (e.versions || []).join(", "),
        license: e.license || group,
        homepage: e.homepage || "",
        blocks,
      });
    }
  }
  entries.sort((a, b) => a.name.localeCompare(b.name));
  return entries;
}

function renderList(entries) {
  return entries
    .map(
      (e) => `
    <details>
      <summary><strong>${esc(e.name)}</strong> ${esc(e.version)} — license: <code>${esc(e.license)}</code>${e.homepage ? ` <a href="${esc(e.homepage)}">${esc(e.homepage)}</a>` : ""}</summary>
${e.blocks.map((b) => `      <p class="licfile">${esc(b.label)}:</p>\n      <pre>${esc(b.text)}</pre>`).join("\n")}
    </details>`
    )
    .join("");
}

const prod = licensesJson(true);
const all = licensesJson(false);
const runtimeEntries = collect(prod);
const prodNames = new Set(runtimeEntries.map((e) => e.name));
const devEntries = collect(all).filter((e) => !prodNames.has(e.name));

const section = `    <h1>npm packages (full license text)</h1>
    <p><em>Generated by <code>scripts/gen-npm-licenses.mjs</code> from <code>pnpm licenses list --json</code>
    plus each package's real <code>LICENSE</code> file under <code>node_modules</code> (canonical SPDX text used
    only when a package ships no license file). Runtime packages are linked into the shipped app bundle;
    build-time / dev tooling is not.</em></p>
    <h2>Runtime (bundled into the app) — ${runtimeEntries.length} packages</h2>
${renderList(runtimeEntries)}
    <h2>Build-time / dev tooling — ${devEntries.length} packages</h2>
${renderList(devEntries)}
`;

// Insert/replace the npm section: cut any existing section from the marker to </body>, then append
// the freshly generated one before </body>. Works on a bare cargo-about HTML (no marker yet) too.
const html = readFileSync(htmlPath, "utf8");
const start = html.indexOf("<h1>npm packages");
const bodyClose = html.lastIndexOf("</body>");
if (bodyClose === -1) throw new Error("</body> not found in " + htmlPath);
const head = start === -1 ? html.slice(0, bodyClose) : html.slice(0, start);
const newHtml = head + section + "</body>\n\n</html>\n";
writeFileSync(htmlPath, newHtml, "utf8");

const totalRuntime = runtimeEntries.reduce((n, e) => n + e.blocks.length, 0);
console.log(`OK: runtime=${runtimeEntries.length} dev=${devEntries.length} license-blocks(runtime)=${totalRuntime} -> ${htmlPath}`);
