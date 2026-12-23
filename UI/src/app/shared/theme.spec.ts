/** The colors of styles.css, in light and dark: every text can be read on every background it is used on (WCAG AA). */
describe('color tokens', () => {
  const pairs = `
    ink: bg card soft segment, mute: bg card soft track, brand: bg card soft, on-brand: brand, on-tint: tint, mute: tint,
    on-hero: hero, on-hero-2: hero, get: bg card soft tint get-bg, owe: bg card soft tint owe-bg, err: bg card soft err-bg, on-err: err,
    food: food-bg, travel: travel-bg, transport: transport-bg, utilities: utilities-bg, housing: housing-bg,
    on-avatar: avatar-0 avatar-1 avatar-2 avatar-3 avatar-4`;

  const rules = [...document.styleSheets].flatMap(sheet => [...sheet.cssRules]);
  const root = (list: CSSRule[]) => list.filter(rule => rule instanceof CSSStyleRule && rule.selectorText === ':root'
    && rule.style.getPropertyValue('--ink')) as CSSStyleRule[];
  const [light] = root(rules);
  const [dark] = root(rules.filter(rule => rule instanceof CSSMediaRule && rule.conditionText.includes('dark'))
    .flatMap(rule => [...(rule as CSSMediaRule).cssRules]));

  function luminance(color: string): number {
    const canvas = document.createElement('canvas').getContext('2d')!;
    canvas.fillStyle = color;
    canvas.fillRect(0, 0, 1, 1);
    const [r, g, b] = [...canvas.getImageData(0, 0, 1, 1).data].map(c => c / 255).map(c => c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  }

  for (const theme of ['light', 'dark']) {
    it(`have a contrast of at least 4.5:1 in ${theme}`, () => {
      const token = (name: string) => {
        const value = theme === 'dark' && dark.style.getPropertyValue(`--${name}`) || light.style.getPropertyValue(`--${name}`);
        expect(value).withContext(name).toBeTruthy();
        return luminance(value.trim());
      };
      for (const [text, backgrounds] of pairs.split(',').map(pair => pair.trim().split(': '))) {
        for (const background of backgrounds.split(' ')) {
          const [a, b] = [token(text), token(background)].sort((x, y) => y - x);
          expect((a + 0.05) / (b + 0.05)).withContext(`${text} on ${background}`).toBeGreaterThanOrEqual(4.5);
        }
      }
    });
  }
});
