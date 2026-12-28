// Everything comes from the files that were installed with RCM. The page has no network access.
import { renderWhatsNew, whatsNewConformance } from './whats-new.js';

const { version, support, supportLink, pro, edition, website, tab, releases, docs, words } = window.rcm;
const page = document.getElementById('page');
const esc = s => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
const inline = s => esc(s)
  .replace(/`([^`]+)`/g, '<code>$1</code>')
  .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
  .replace(/\[([^\]]+)\]\((https:\/\/[^)\s]+)\)/g, '<a href="$2">$1</a>');

/** The part of Markdown that RCM's own pages use: headings, lists, tables and paragraphs. */
function markdown(text) {
  return text.trim().split(/\r?\n\r?\n+/).map(block => {
    const lines = block.split(/\r?\n/);
    const heading = /^(#{2,3}) (.*)$/.exec(lines[0]);
    if (heading) return `<h${heading[1].length}>${inline(heading[2])}</h${heading[1].length}>` + (lines.length > 1 ? markdown(lines.slice(1).join('\n')) : '');
    if (lines[0].startsWith('|')) {
      const row = (line, cell) => '<tr>' + line.replace(/^\||\|\s*$/g, '').split('|').map(c => `<${cell}>${inline(c.trim())}</${cell}>`).join('') + '</tr>';
      return `<table><thead>${row(lines[0], 'th')}</thead><tbody>${lines.slice(2).map(l => row(l, 'td')).join('')}</tbody></table>`;
    }
    if (lines.every(l => /^- /.test(l))) return `<ul>${lines.map(l => `<li>${inline(l.slice(2))}</li>`).join('')}</ul>`;
    if (lines.every(l => /^\d+\. /.test(l))) return `<ol>${lines.map(l => `<li>${inline(l.replace(/^\d+\. /, ''))}</li>`).join('')}</ol>`;
    return `<p>${inline(lines.join(' '))}</p>`;
  }).join('');
}

function showDocs(index = 0) {
  page.innerHTML = '<div class="docs"><aside></aside><article></article></div>';
  const list = page.querySelector('aside');
  docs.forEach((doc, i) => {
    const button = document.createElement('button');
    button.textContent = doc.title;
    if (i === index) button.setAttribute('aria-current', 'page');
    button.onclick = () => showDocs(i);
    list.append(button);
  });
  page.querySelector('article').innerHTML = `<h1>${esc(docs[index].title)}</h1>` + markdown(docs[index].text);
  page.scrollTop = 0;
}

function showSupport() {
  page.innerHTML = `<article>${pro ? `<h1>Support from Invardia</h1>
<p>Remote Connect Manager is a product from Invardia. Write to us if something doesn't work, or if you have a question.</p>
<p><a class="button" href="${esc(supportLink)}">Get support</a></p>
<p>The button opens a new mail to <strong>${esc(support)}</strong>.</p>` : `<h1>Help from the community</h1>
<p>This is the Community edition of Remote Connect Manager, a product from Invardia. Questions and errors are answered on GitHub. Support by mail from Invardia is part of Pro.</p>
<p><a class="button" href="${esc(supportLink)}">Ask on GitHub</a></p>
<p>The button opens <strong>${esc(support)}</strong>. Everybody can read what you write there.</p>`}
<h2>Please tell us</h2>
<ul><li>What you did, and what happened</li><li>The text of the message you saw, or a screenshot</li><li>Your version of RCM: <strong>${esc(edition)} ${esc(version)}</strong></li></ul>
<h2>Please don't send</h2>
<ul><li>Passwords, codes from your second factor, or private keys. We never ask for them.</li><li>Pictures that show names or addresses you don't want to share.</li></ul>
<h2>Read more</h2>
<p><a href="${esc(website)}">invardia.com</a></p>
<p>For questions about your Keeper account or subscription, contact <a href="https://www.keepersecurity.com/support.html">Keeper Security</a>.</p></article>`;
}

const pages = {
  'whats-new': ["What's new", () => renderWhatsNew(page, releases, { productName: 'Remote Connect Manager' })],
  docs: ['Documentation', () => showDocs()],
  words: ['Word list', () => { page.innerHTML = `<article><h1>Word list</h1>${markdown(words)}</article>`; }],
  support: ['Support', showSupport],
};

function open(name) {
  document.querySelectorAll('#tabs button').forEach(b => b.setAttribute('aria-selected', String(b.dataset.page === name)));
  pages[name][1]();
  page.scrollTop = 0;
}

for (const [name, [title]] of Object.entries(pages)) {
  const button = document.createElement('button');
  button.textContent = title;
  button.dataset.page = name;
  button.setAttribute('role', 'tab');
  button.onclick = () => open(name);
  document.getElementById('tabs').append(button);
}
open(tab in pages ? tab : 'docs');
window.openHelp = open;
// Read by the check on the build machine.
window.helpProblems = releases.flatMap(r => whatsNewConformance(r).map(p => `${r.version}: ${p}`));
