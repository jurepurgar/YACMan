const repositoryUrl = 'https://github.com/jurepurgar/YACMan';
const apiUrl = 'https://api.github.com/repos/jurepurgar/YACMan/releases';
const releaseStatus = document.getElementById('release-status');
const changelogStatus = document.getElementById('changelog-status');
const changelogEntries = document.getElementById('changelog-entries');
const loadMore = document.getElementById('load-more');
let nextPage = 1;

async function getReleases(url) {
  const response = await fetch(url, { headers: { Accept: 'application/vnd.github.html+json' } });
  if (!response.ok) {
    throw new Error(`GitHub returned HTTP ${response.status}`);
  }
  return response.json();
}

function setDownload(release, id, pattern, label) {
  const asset = release.assets.find(item => item.state === 'uploaded' && pattern.test(item.name));
  if (!asset) {
    return;
  }

  const link = document.getElementById(id);
  link.href = `${repositoryUrl}/releases/download/${encodeURIComponent(release.tag_name)}/${encodeURIComponent(asset.name)}`;
  link.removeAttribute('target');
  link.textContent = label;
}

async function loadLatestRelease() {
  try {
    const release = await getReleases(`${apiUrl}/latest`);
    if (typeof release.tag_name !== 'string' || !Array.isArray(release.assets)) {
      throw new Error('GitHub returned an invalid release');
    }
    setDownload(release, 'download-msi', /^YACMan-\d+\.\d+\.\d+-win-x64\.msi$/, 'Download MSI');
    setDownload(release, 'download-exe', /^YACMan\.exe$/, 'Download EXE');
    releaseStatus.textContent = `Latest stable release: ${release.tag_name}. For any other downloads, visit GitHub Releases.`;
  } catch (error) {
    console.warn('Could not load the latest release:', error);
    releaseStatus.textContent = 'Latest release details are unavailable. Find available downloads on GitHub Releases.';
  }
}

const allowedTags = new Set([
  'A', 'P', 'BR', 'UL', 'OL', 'LI', 'STRONG', 'EM', 'DEL', 'CODE', 'PRE',
  'BLOCKQUOTE', 'H1', 'H2', 'H3', 'H4', 'H5', 'H6', 'HR', 'TABLE', 'THEAD',
  'TBODY', 'TR', 'TH', 'TD', 'DETAILS', 'SUMMARY'
]);
const discardedTags = new Set(['SCRIPT', 'STYLE', 'SVG', 'MATH', 'IFRAME', 'OBJECT']);

function copyReleaseNode(source, target, baseUrl) {
  if (source.nodeType === Node.TEXT_NODE) {
    target.appendChild(document.createTextNode(source.textContent));
    return;
  }
  if (source.nodeType !== Node.ELEMENT_NODE || discardedTags.has(source.tagName)) {
    return;
  }

  let destination = target;
  if (allowedTags.has(source.tagName)) {
    destination = document.createElement(source.tagName.toLowerCase());
    if (source.tagName === 'A') {
      try {
        const url = new URL(source.getAttribute('href'), baseUrl);
        if (url.protocol === 'https:' || url.protocol === 'http:') {
          destination.href = url.href;
          if (url.hostname.toLowerCase() === 'github.com') {
            destination.target = '_blank';
            destination.rel = 'noopener noreferrer';
          }
        }
      } catch (error) {
        console.warn('Invalid link in release notes:', error);
      }
    }
    target.appendChild(destination);
  }
  for (const child of source.childNodes) {
    copyReleaseNode(child, destination, baseUrl);
  }
}

function appendRelease(release) {
  const article = document.createElement('article');
  article.className = 'release-entry';
  const heading = document.createElement('h3');
  const link = document.createElement('a');
  link.href = `${repositoryUrl}/releases/tag/${encodeURIComponent(release.tag_name)}`;
  link.target = '_blank';
  link.rel = 'noopener noreferrer';
  link.textContent = release.name || release.tag_name;
  heading.appendChild(link);
  article.appendChild(heading);

  const published = new Date(release.published_at);
  if (release.published_at && !Number.isNaN(published.getTime())) {
    const date = document.createElement('p');
    date.className = 'release-date';
    date.textContent = `${new Intl.DateTimeFormat('en', { dateStyle: 'long', timeZone: 'UTC' }).format(published)}${release.prerelease ? ' · Pre-release' : ''}`;
    article.appendChild(date);
  }

  if (release.body_html) {
    const notes = document.createElement('div');
    notes.className = 'release-notes';
    const parsed = new DOMParser().parseFromString(release.body_html, 'text/html');
    for (const child of parsed.body.childNodes) {
      copyReleaseNode(child, notes, link.href);
    }
    article.appendChild(notes);
  }
  changelogEntries.appendChild(article);
}

async function loadChangelog() {
  loadMore.disabled = true;
  try {
    const releases = await getReleases(`${apiUrl}?per_page=10&page=${nextPage}`);
    if (!Array.isArray(releases) || releases.some(release => typeof release.tag_name !== 'string')) {
      throw new Error('GitHub returned an invalid release list');
    }
    for (const release of releases) {
      appendRelease(release);
    }
    changelogStatus.textContent = nextPage === 1 && releases.length === 0
      ? 'No published releases yet. Check GitHub Releases for updates.'
      : '';
    nextPage += 1;
    loadMore.hidden = releases.length < 10;
  } catch (error) {
    console.warn('Could not load the changelog:', error);
    changelogStatus.textContent = 'Release notes could not be loaded. View the changelog on GitHub Releases.';
  } finally {
    loadMore.disabled = false;
  }
}

if (releaseStatus) {
  loadLatestRelease();
}
if (loadMore && changelogStatus && changelogEntries) {
  loadMore.addEventListener('click', loadChangelog);
  loadChangelog();
}
