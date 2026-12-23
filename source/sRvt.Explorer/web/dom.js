// Small helpers that every part of the page uses.
// Everything a capture holds goes into the page as text, never as markup: it can come from anyone.

export function el(tag, attributes = {}, ...children) {
  const node = document.createElement(tag);
  for (const [name, value] of Object.entries(attributes)) {
    if (value === undefined || value === null || value === false) continue;
    if (name.startsWith('on')) node.addEventListener(name.slice(2), value);
    else if (name === 'checked') node.checked = value;
    else node.setAttribute(name, value === true ? '' : value);
  }
  node.append(...children.flat().filter(c => c !== null && c !== undefined && c !== false));
  return node;
}

export const number = n => Number(n).toLocaleString('en-US');
export const plural = (n, one, many = one + 's') => `${number(n)} ${n === 1 ? one : many}`;
export const shortClass = name => (name || '').replace(/^Autodesk\.Revit\.DB\./, '');
export const shortCategory = name => (name || '').replace(/^OST_/, '');

async function read(path, parameters) {
  const query = new URLSearchParams();
  for (const [name, value] of Object.entries(parameters))
    for (const one of [value].flat()) if (one !== undefined && one !== null) query.append(name, one);
  let response;
  try {
    response = await fetch(`${path}?${query}`);
  } catch {
    throw new Error('The explorer does not answer. Is it still running?');
  }
  if (response.status === 404) return null;
  if (!response.ok) throw new Error(`The explorer answered ${response.status}.`);
  return response;
}

/** What the server has at a path, or null where it has nothing. */
export const get = async (path, parameters = {}) => (await read(path, parameters))?.json() ?? null;

/** The same as the text that was sent, for a copy. */
export const getText = async (path, parameters = {}) => (await read(path, parameters))?.text() ?? null;

export const copyText = text => navigator.clipboard.writeText(text);
