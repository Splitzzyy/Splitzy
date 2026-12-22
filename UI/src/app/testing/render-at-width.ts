/**
 * A static copy of the element in an iframe of that width, so media queries apply as in a window that wide. The styles
 * are copied as text: a stylesheet link would load later. Remove the iframe when done.
 */
export function renderAtWidth(element: HTMLElement, width: number): Document {
  const css = [...document.styleSheets].flatMap(sheet => [...sheet.cssRules])
    .filter(rule => !(rule instanceof CSSImportRule)).map(rule => rule.cssText).join('\n');
  const frame = document.createElement('iframe');
  frame.style.cssText = `position: absolute; border: 0; width: ${width}px; height: 900px`;
  document.body.append(frame);
  const page = frame.contentDocument!;
  page.open();
  page.write(`<!doctype html><style>${css}\n* { animation: none !important }</style>${element.outerHTML}`);
  page.close();
  return page;
}
