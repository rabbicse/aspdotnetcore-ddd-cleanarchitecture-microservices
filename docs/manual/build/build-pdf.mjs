// Builds docs/manual/digital-wallet-manual.pdf from the manual's Markdown chapters.
//
//   cd docs/manual/build && npm ci && npm run build
//
// Steps: Markdown -> one HTML document (title page, contents, chapters) -> PDF printed by a local Chrome or Edge
// (puppeteer-core; set CHROME_PATH to choose the browser) -> page numbers, running headers and metadata added with
// pdf-lib. The contents' page numbers come from a first print: every heading carries an invisible marker, pdf.js
// finds the page each marker landed on, and the second print fills the numbers in (same layout, markers removed).

import { readFile, writeFile, mkdir, readdir } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { Marked } from 'marked';
import hljs from 'highlight.js';
import puppeteer from 'puppeteer-core';
import { PDFDocument, PDFName, PDFDict, PDFHexString, StandardFonts, rgb } from 'pdf-lib';
import * as pdfjs from 'pdfjs-dist/legacy/build/pdf.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const manualDir = path.resolve(here, '..');
const outDir = path.join(here, 'out');
const pdfPath = path.join(manualDir, 'digital-wallet-manual.pdf');

const TITLE = 'Digital Wallet System — Developer & Operator Manual';
const AUTHOR = 'Md Mehedi Hasan';
const REPO_BLOB = 'https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/';
const buildDate = new Date();
const dateText = buildDate.toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' });

// ---- 1. Markdown -> HTML ------------------------------------------------------------------------------------

const chapterFiles = (await readdir(manualDir)).filter((f) => /^\d{2}-.+\.md$/.test(f)).sort();
if (chapterFiles.length === 0) throw new Error('No chapter files (NN-name.md) found in ' + manualDir);

const slugify = (text) =>
  text.toLowerCase().replace(/<[^>]+>/g, '').replace(/[`*_]/g, '').replace(/&[a-z]+;/g, '')
    .replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '');

const headings = []; // { id, depth, text, chapter }
const usedIds = new Set();
let headingCounter = 0;

function uniqueId(base) {
  let id = base || 'section';
  for (let n = 2; usedIds.has(id); n++) id = `${base}-${n}`;
  usedIds.add(id);
  return id;
}

function rewriteHref(href, sourceFile) {
  if (!href || /^(https?:|mailto:|#)/.test(href)) return href;
  const [file, anchor] = href.split('#');
  if (/^\d{2}-.+\.md$/.test(file)) return anchor ? `#${file.replace(/\.md$/, '')}--${anchor}` : `#${file.replace(/\.md$/, '')}`;
  if (file === 'README.md' || file === '') return anchor ? `#${anchor}` : '#contents';
  // Any other relative link points into the repository: link to it on GitHub.
  const repoPath = path.posix.normalize(path.posix.join('docs/manual', file));
  return REPO_BLOB + repoPath + (anchor ? `#${anchor}` : '');
}

function renderChapter(markdown, file, markers) {
  const chapterId = file.replace(/\.md$/, '');
  const marked = new Marked({ gfm: true });
  marked.use({
    renderer: {
      heading({ tokens, depth, text }) {
        const inner = this.parser.parseInline(tokens);
        const plain = inner.replace(/<[^>]+>/g, '').replace(/&amp;/g, '&').replace(/&lt;/g, '<').replace(/&gt;/g, '>')
          .replace(/&quot;/g, '"').replace(/&#39;/g, "'");
        const id = depth === 1 ? uniqueId(chapterId) : uniqueId(`${chapterId}--${slugify(text)}`);
        const key = `MK${String(++headingCounter).padStart(4, '0')}Q`;
        headings.push({ id, depth, text: plain, chapter: chapterId, key });
        const marker = markers ? `<span class="marker">${key}</span>` : '';
        return `<h${depth} id="${id}">${marker}${inner}</h${depth}>\n`;
      },
      code({ text, lang }) {
        const language = (lang || '').trim().split(/\s+/)[0];
        let body;
        if (language && hljs.getLanguage(language)) body = hljs.highlight(text, { language }).value;
        else body = text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
        return `<pre><code class="hljs">${body}</code></pre>\n`;
      },
      image({ href, title, text }) {
        const abs = pathToFileURL(path.resolve(manualDir, href)).href;
        return `<figure><img src="${abs}" alt="${text.replace(/"/g, '&quot;')}"><figcaption>${text}</figcaption></figure>`;
      },
      link({ href, title, tokens }) {
        const inner = this.parser.parseInline(tokens);
        return `<a href="${rewriteHref(href, file)}"${title ? ` title="${title}"` : ''}>${inner}</a>`;
      },
      paragraph({ tokens }) {
        // A paragraph holding only an image becomes the figure itself (no <p> around a block element).
        if (tokens.length === 1 && tokens[0].type === 'image') return this.parser.parseInline(tokens);
        return `<p>${this.parser.parseInline(tokens)}</p>\n`;
      },
    },
  });
  return `<section class="chapter" id="sec-${chapterId}">\n${marked.parse(markdown)}</section>\n`;
}

async function buildHtml(pageOf, markers) {
  headings.length = 0;
  usedIds.clear();
  headingCounter = 0;
  usedIds.add('contents');
  let chapters = '';
  for (const file of chapterFiles) {
    const md = await readFile(path.join(manualDir, file), 'utf8');
    chapters += renderChapter(md, file, markers);
  }

  const tocItems = headings
    .filter((h) => h.depth <= 2)
    .map((h) => {
      const page = pageOf?.get(h.key) ?? '000';
      return `<li class="l${h.depth}"><a href="#${h.id}"><span class="t">${escapeHtml(h.text)}</span>` +
        `<span class="dots"></span><span class="p">${page}</span></a></li>`;
    })
    .join('\n');

  const css = await readFile(path.join(here, 'manual.css'), 'utf8');
  const hljsCss = await readFile(path.join(here, 'node_modules/highlight.js/styles/github.css'), 'utf8');

  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>${escapeHtml(TITLE)}</title>
<style>${hljsCss}</style>
<style>${css}</style>
</head>
<body>
<section class="title-page">
  <div class="band">
    <div class="kicker">Developer &amp; Operator Manual</div>
    <h1 class="doc-title">Digital Wallet System</h1>
    <p class="subtitle">DDD, Clean Architecture, CQRS and event-driven microservices on .NET 10 and Go</p>
    <p class="summary">How the system is designed, how to run it locally, how to operate and troubleshoot it, and how
    to extend it: KYC, Screening, Wallet, Payout, Notification, Accounting, Audit, Analytics, Realtime and the
    gateway, with the web and mobile clients.</p>
  </div>
  <div class="meta">
    <div><div class="author">${AUTHOR}</div><div>github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices</div></div>
    <div style="text-align:right">${dateText}</div>
  </div>
</section>
<nav class="toc" id="contents">
<h1>Contents</h1>
<ol>
${tocItems}
</ol>
</nav>
${chapters}
</body>
</html>`;
}

function escapeHtml(s) {
  return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

// ---- 2. HTML -> PDF -----------------------------------------------------------------------------------------

function findBrowser() {
  const candidates = [
    process.env.CHROME_PATH,
    'C:/Program Files/Google/Chrome/Application/chrome.exe',
    'C:/Program Files (x86)/Google/Chrome/Application/chrome.exe',
    'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
    '/usr/bin/google-chrome',
    '/usr/bin/chromium',
    '/usr/bin/chromium-browser',
    '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
  ].filter(Boolean);
  const found = candidates.find((p) => existsSync(p));
  if (!found) throw new Error('No Chrome or Edge found: set CHROME_PATH');
  return found;
}

async function printPdf(browser, html, file) {
  const htmlPath = path.join(outDir, file.replace(/\.pdf$/, '.html'));
  await writeFile(htmlPath, html, 'utf8');
  const page = await browser.newPage();
  await page.emulateMediaFeatures([
    { name: 'prefers-color-scheme', value: 'light' },
    { name: 'prefers-reduced-motion', value: 'reduce' },
  ]);
  await page.goto(pathToFileURL(htmlPath).href, { waitUntil: 'load', timeout: 120000 });
  await page.evaluate(async () => {
    await document.fonts.ready;
    await Promise.all([...document.images].map((img) => img.decode().catch(() => {})));
  });
  const bytes = await page.pdf({
    format: 'A4',
    printBackground: true,
    preferCSSPageSize: true,
    displayHeaderFooter: false,
    outline: true,
    tagged: true,
    timeout: 300000,
  });
  await page.close();
  return Buffer.from(bytes);
}

async function markerPages(pdfBytes) {
  const doc = await pdfjs.getDocument({ data: new Uint8Array(pdfBytes), useSystemFonts: true, verbosity: 0 }).promise;
  const pages = new Map();
  for (let i = 1; i <= doc.numPages; i++) {
    const content = await (await doc.getPage(i)).getTextContent();
    const text = content.items.map((it) => it.str).join('');
    for (const m of text.matchAll(/MK\d{4}Q/g)) if (!pages.has(m[0])) pages.set(m[0], i);
  }
  return { pages, count: doc.numPages };
}

// ---- 3. Page numbers, running headers, metadata -------------------------------------------------------------

async function finish(pdfBytes, chapterStarts) {
  const pdf = await PDFDocument.load(pdfBytes);
  const font = await pdf.embedFont(StandardFonts.Helvetica);
  const pages = pdf.getPages();
  const total = pages.length;
  const grey = rgb(0.42, 0.45, 0.52);
  const line = rgb(0.84, 0.86, 0.9);
  const mm = 72 / 25.4;

  pages.forEach((page, index) => {
    const number = index + 1;
    if (number === 1) return; // title page
    const { width, height } = page.getSize();
    const left = 17 * mm;
    const right = width - 17 * mm;

    const footer = `${number} / ${total}`;
    const fw = font.widthOfTextAtSize(footer, 8);
    page.drawText(footer, { x: right - fw, y: 9 * mm, size: 8, font, color: grey });
    page.drawText('Digital Wallet System — Developer & Operator Manual', { x: left, y: 9 * mm, size: 8, font, color: grey });

    const chapter = [...chapterStarts].reverse().find((c) => c.page <= number);
    if (chapter && chapter.page !== number) {
      const label = chapter.title;
      const lw = font.widthOfTextAtSize(label, 8);
      page.drawText(label, { x: right - lw, y: height - 12 * mm, size: 8, font, color: grey });
      page.drawLine({ start: { x: left, y: height - 13.5 * mm }, end: { x: right, y: height - 13.5 * mm }, thickness: 0.5, color: line });
    }
  });

  fixOutline(pdf);
  pdf.setTitle(TITLE, { showInWindowTitleBar: true });
  pdf.setAuthor(AUTHOR);
  pdf.setSubject('Architecture, setup, operations and extension guide of the Digital Wallet System');
  pdf.setKeywords(['DDD', 'Clean Architecture', 'CQRS', 'event sourcing', 'microservices', '.NET', 'Go', 'Kafka']);
  pdf.setCreator(AUTHOR);
  pdf.setProducer('build-pdf.mjs (Chrome, pdf-lib)');
  pdf.setCreationDate(buildDate);
  pdf.setModificationDate(buildDate);
  return Buffer.from(await pdf.save());
}

// Chrome names some bookmarks twice ("2. Architecture2. Architecture"); keep one copy of the text.
function fixOutline(pdf) {
  const outlines = pdf.catalog.lookupMaybe(PDFName.of('Outlines'), PDFDict);
  const visit = (item) => {
    while (item) {
      const title = item.lookup(PDFName.of('Title'));
      if (title && typeof title.decodeText === 'function') {
        const text = title.decodeText();
        const half = text.length / 2;
        if (text.length % 2 === 0 && text.slice(0, half) === text.slice(half)) {
          item.set(PDFName.of('Title'), PDFHexString.fromText(text.slice(0, half)));
        }
      }
      visit(item.lookupMaybe(PDFName.of('First'), PDFDict));
      item = item.lookupMaybe(PDFName.of('Next'), PDFDict);
    }
  };
  if (outlines) visit(outlines.lookupMaybe(PDFName.of('First'), PDFDict));
}

// ---- main ---------------------------------------------------------------------------------------------------

await mkdir(outDir, { recursive: true });
const browser = await puppeteer.launch({
  executablePath: findBrowser(),
  headless: true,
  args: ['--allow-file-access-from-files', '--disable-gpu', '--font-render-hinting=none'],
});
try {
  // Pass 1: placeholders in the contents, markers in the headings.
  const first = await printPdf(browser, await buildHtml(null, true), 'pass1.pdf');
  const { pages: pageOf, count: count1 } = await markerPages(first);
  const missing = headings.filter((h) => !pageOf.has(h.key));
  if (missing.length) console.warn(`warning: ${missing.length} heading(s) not located, e.g. "${missing[0].text}"`);

  // Pass 2: the real page numbers (same width as the placeholders, so the layout does not move).
  const html2 = await buildHtml(pageOf, true);
  const second = await printPdf(browser, html2, 'pass2.pdf');
  const { pages: pageOf2, count: count2 } = await markerPages(second);
  const moved = headings.filter((h) => h.depth <= 2 && pageOf2.get(h.key) !== pageOf.get(h.key));
  if (moved.length || count1 !== count2) {
    throw new Error(`Layout changed between passes (${moved.length} headings moved, ${count1} vs ${count2} pages)`);
  }

  // Final print without the markers (they are absolutely positioned, so nothing moves).
  const finalHtml = await buildHtml(pageOf, false);
  const printed = await printPdf(browser, finalHtml, 'final.pdf');

  const chapterStarts = headings
    .filter((h) => h.depth === 1)
    .map((h) => ({ title: h.text, page: pageOf.get(h.key) }))
    .filter((c) => c.page);
  const finished = await finish(printed, chapterStarts);
  await writeFile(pdfPath, finished);
  console.log(`wrote ${path.relative(process.cwd(), pdfPath)}: ${count2} pages, ${(finished.length / 1024).toFixed(0)} KiB`);
} finally {
  await browser.close();
}
