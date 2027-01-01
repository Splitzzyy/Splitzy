import { Location } from '@angular/common';
import { Component, afterNextRender, inject, input } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { IconComponent } from '../../shared/icon.component';

/** Frame and text styles of /terms and /privacy (#273). They are for everyone, signed in or not. */
@Component({
  selector: 'app-legal-page',
  imports: [IconComponent, RouterLink],
  template: `
    <div class="min-h-dvh bg-bg text-base leading-[1.6] text-ink">
      <header class="mx-auto flex max-w-[720px] items-center justify-between gap-3 px-5 pt-5">
        <a routerLink="/" class="flex min-h-11 items-center gap-2.5 text-[26px] leading-none font-bold tracking-[-.04em]">
          <img src="logo.svg" alt="" width="38" height="38">Splitzy</a>
        <button type="button" class="btn btn-outline btn-sm" (click)="back()"><app-icon name="chevron-left" [size]="18" />Back</button>
      </header>
      <main class="mx-auto flex max-w-[720px] flex-col gap-4 px-5 pt-8 pb-16 wrap-anywhere [&_a]:font-semibold [&_a]:text-brand [&_a]:underline
        [&_h2]:mt-5 [&_h2]:text-[22px] [&_h2]:leading-tight [&_h2]:font-bold [&_h2]:tracking-[-.03em] [&_li]:pl-1 [&_ul]:flex [&_ul]:list-disc [&_ul]:flex-col [&_ul]:gap-2 [&_ul]:pl-5">
        <div>
          <h1 class="text-[34px] leading-[1.15] font-bold tracking-[-.03em]">{{ heading() }}</h1>
          <p class="mt-1.5 text-mute">Last updated: {{ updated() }}</p>
        </div>
        <ng-content />
      </main>
    </div>`
})
export class LegalPageComponent {
  readonly heading = input.required<string>();
  readonly updated = input.required<string>();
  private readonly router = inject(Router);
  private readonly location = inject(Location);

  constructor() {
    // Marks this entry of the history when the one before it is a page of the app. Going back and reloading keep the mark
    const opening = this.router.getCurrentNavigation();
    if (opening?.previousNavigation && opening.trigger === 'imperative')
      this.location.replaceState(this.location.path(true), '', { ...this.location.getState() as object, fromApp: true });
    afterNextRender(() => scrollTo(0, 0)); // the links are at the end of long pages
  }

  /** To where the person came from in the app, otherwise to the start. An installed app has no back button of its own on an iPhone. */
  back(): void {
    if ((this.location.getState() as { fromApp?: boolean } | null)?.fromApp) this.location.back();
    else this.router.navigateByUrl('/');
  }
}
