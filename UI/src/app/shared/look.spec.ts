import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';

import { ExpenseCategory } from '../splitz/splitz.model';
import { AvatarComponent } from './avatar.component';
import { IconComponent } from './icon.component';
import { ICONS } from './icons';
import { groupLook } from './group-look';
import { Look, lookOf, LOOKS, strongColor, TileComponent } from './tile.component';

@Component({
  imports: [AvatarComponent, IconComponent, TileComponent],
  template: `
    <app-icon name="bell" [size]="18" />
    <app-tile [category]="category" [icon]="icon" [look]="look" />
    <app-avatar [name]="name" [userId]="userId" />`
})
class Host {
  category: ExpenseCategory | 'payment' | null | undefined;
  icon?: 'users';
  look?: Look;
  name: string | null = 'Ann';
  userId: number | null = 7;
}

describe('icon, tile and avatar', () => {
  function render(values: Partial<Host> = {}) {
    const fixture = TestBed.createComponent(Host);
    Object.assign(fixture.componentInstance, values);
    fixture.detectChanges();
    const find = (selector: string) => fixture.nativeElement.querySelector(selector) as HTMLElement;
    return { find, path: () => find('app-tile path').getAttribute('d')!, tile: () => getComputedStyle(find('app-tile')) };
  }

  it('draws the icon in the asked size, hidden from screen readers', () => {
    const { find } = render();
    expect(find('app-icon path').getAttribute('d')).toBe(ICONS['bell']);
    expect(find('app-icon svg').getBoundingClientRect().width).toBe(18);
    expect(find('app-icon').getAttribute('aria-hidden')).toBe('true');
  });

  const own: Partial<Record<ExpenseCategory, keyof typeof ICONS>> = {
    [ExpenseCategory.Food]: 'utensils', [ExpenseCategory.Travel]: 'luggage', [ExpenseCategory.Transportation]: 'car',
    [ExpenseCategory.Utilities]: 'zap', [ExpenseCategory.Housing]: 'house', [ExpenseCategory.Shopping]: 'shopping-bag'
  };
  for (const category of Object.values(ExpenseCategory).filter(value => typeof value === 'number')) {
    it(`${ExpenseCategory[category]} has an icon and a color`, () => {
      const { path, tile } = render({ category });
      expect(path()).toBe(ICONS[own[category] ?? 'receipt-text']);
      expect(tile().backgroundColor).not.toBe('rgba(0, 0, 0, 0)');
      expect(tile().color).not.toBe(tile().backgroundColor);
    });
  }

  it('a payment has its own icon, and a missing or unknown category the common one', () => {
    expect(render({ category: 'payment' }).path()).toBe(ICONS['arrow-left-right']);
    for (const category of [undefined, null, 99 as ExpenseCategory]) expect(render({ category }).path()).toBe(ICONS['receipt-text']);
  });

  it('another icon can replace the one of the category', () => {
    expect(render({ icon: 'users' }).path()).toBe(ICONS['users']);
  });

  it('takes the look of a group', () => {
    const trip = render({ look: groupLook('Goa trip') });
    expect(trip.path()).toBe(ICONS['luggage']);
    const color = trip.tile().color;
    expect(color).toBe(render({ category: ExpenseCategory.Travel }).tile().color);
    expect(render({ look: groupLook('Family') }).path()).toBe(ICONS['users']);
  });

  it('gives groups without a known word different colors, the same one each time', () => {
    const names = ['Testing', 'Ladakh', 'Family', 'Badminton', 'Cousins', 'अनु', '😀', ''];
    const colors = names.map(name => groupLook(name).colors);
    expect(names.map(name => groupLook(name).colors)).toEqual(colors);
    expect(colors[0]).not.toBe(colors[1]);
    expect(new Set(colors).size).toBeGreaterThan(3);
    for (const name of names) expect(render({ look: groupLook(name) }).tile().backgroundColor).withContext(name).not.toBe('rgba(0, 0, 0, 0)');
  });

  it('has a strong color for bars and dots, never the nearly black one of the common look', () => {
    expect([strongColor(groupLook('Goa trip')), strongColor(lookOf(null)), strongColor(lookOf(ExpenseCategory.Shopping))]).toEqual(['text-travel', 'text-brand', 'text-brand']);
    for (const look of Object.values(LOOKS)) expect(strongColor(look)).toMatch(/^text-/);
  });

  it('shows the first letter, also of names in other scripts', () => {
    for (const [name, letter] of [['ann', 'A'], [' émile', 'É'], ['अनु', 'अ'], ['😀 Joe', '😀'], ['', '?'], [null, '?']] as const) {
      expect(render({ name }).find('app-avatar').textContent!.trim()).toBe(letter);
    }
  });

  it('a person keeps their color, whatever the name', () => {
    const color = (values: Partial<Host>) => getComputedStyle(render(values).find('app-avatar')).backgroundColor;
    expect(color({ userId: 7, name: 'Ann' })).toBe(color({ userId: 7, name: 'Zoe' }));
    expect(new Set([1, 2, 3, 4, 5].map(userId => color({ userId }))).size).toBe(5);
    expect(color({ userId: null })).not.toBe('rgba(0, 0, 0, 0)');
  });
});
