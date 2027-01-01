import { AfterViewInit, afterNextRender, booleanAttribute, Component, ElementRef, EventEmitter, inject, Injector, Input, OnChanges, OnDestroy, Output, SimpleChanges, ViewChild } from '@angular/core';
import { IconComponent } from './icon.component';

let count = 0;

/**
 * A modal form or details: a card from 1024px, full screen below. It is open as long as it exists, so show it with @if
 * and remove it on (closed). `lead` is shown before the title. Usage: UI/docs/ui-parts.md
 */
@Component({
  selector: 'app-dialog',
  imports: [IconComponent],
  // closedby: Chrome lets a second Escape or Back close a dialog even when (cancel) is prevented
  template: `
    <dialog #dialog [attr.aria-labelledby]="titleId" [attr.closedby]="busy ? 'none' : 'any'" [style.--dialog-width]="maxWidth"
      (cancel)="onCancel($event)" (close)="closed.emit()"
      class="flex-col overflow-hidden p-0 outline-none text-[15px] text-ink backdrop:bg-scrim open:flex"
      [class]="small ? 'm-auto h-fit max-h-[calc(100dvh-32px)] w-[calc(100%-32px)] max-w-[420px] rounded-[28px] bg-card'
        : 'm-0 h-dvh max-h-none w-full max-w-none bg-bg lg:m-auto lg:h-(--dialog-height,fit-content) lg:max-h-[calc(100dvh-40px)] lg:w-[calc(100%-40px)] lg:max-w-(--dialog-width) lg:rounded-dialog'">
      <header class="relative z-20 flex flex-none gap-3" [class]="small ? 'px-6 pt-6' : 'items-center px-5 pt-[max(16px,env(safe-area-inset-top))] lg:px-8 lg:pt-6'">
        <ng-content select="[lead]" />
        <h2 [id]="titleId" class="min-w-0 flex-1 text-xl font-bold tracking-[-.03em] wrap-anywhere" [class.py-2]="!small">{{ title }}</h2>
        @if (!small) {
          <button type="button" aria-label="Close" (click)="close()" [disabled]="busy"
            class="btn btn-sm w-11 flex-none self-start bg-track px-0 text-ink"><app-icon name="x" [size]="19" [stroke]="2.2" /></button>
        }
      </header>
      <div class="min-h-0 flex-1 overflow-y-auto overscroll-contain" [class]="small ? 'px-6 pt-2 pb-5' : 'px-5 pt-4 pb-5 lg:px-8'"><ng-content /></div>
      <footer class="flex-none empty:hidden" [class]="small ? 'px-6 pb-6' : 'px-5 pt-4 pb-[max(20px,env(safe-area-inset-bottom))] max-lg:border-t max-lg:border-line lg:px-8 lg:pb-7'"><ng-content select="[footer]" /></footer>
    </dialog>`
})
export class DialogComponent implements AfterViewInit, OnChanges, OnDestroy {
  @Input({ required: true }) title!: string;
  /** While saving: Escape, Back, the backdrop and the close button do nothing. */
  @Input() busy = false;
  /** From 1024px, as a CSS length */
  @Input() maxWidth = '460px';
  /** A question: a box in the middle at every width, without a close button, so its buttons need the safe answer */
  @Input({ transform: booleanAttribute }) small = false;
  /** From now on content that loads scrolls instead of making the card taller: a card in the middle would move its buttons, away from under a click */
  @Input() steady = false;
  /** The person closed it. Not sent when the parent removes the dialog itself. */
  @Output() closed = new EventEmitter<void>();

  private readonly injector = inject(Injector);
  @ViewChild('dialog', { static: true }) private dialog!: ElementRef<HTMLDialogElement>;
  readonly titleId = `dialog-title-${++count}`;
  private opener: Element | null = null;
  private lastFocus: Element | null = null;

  ngAfterViewInit(): void {
    this.opener = document.activeElement;
    this.dialog.nativeElement.showModal();
  }

  ngOnChanges({ busy, steady }: SimpleChanges): void {
    // With what is shown together with this change, e.g. the question
    if (steady) afterNextRender(() => {
      const { style } = this.dialog.nativeElement;
      if (this.steady) style.setProperty('--dialog-height', getComputedStyle(this.dialog.nativeElement).height);
      else style.removeProperty('--dialog-height');
    }, { injector: this.injector });
    if (!busy || busy.firstChange) return;
    // A button that is disabled while saving loses the focus; give it back once it is enabled again
    if (this.busy) this.lastFocus = document.activeElement;
    else queueMicrotask(() => this.focusIfLost(this.lastFocus));
  }

  /** Removed by the parent, e.g. after saving: only close() lets the browser give the focus back */
  ngOnDestroy(): void {
    this.focusIfLost(this.opener);
  }

  /** Escape. A method, because Angular prevents the event when a listener's expression is false. */
  onCancel(event: Event): void {
    if (this.busy) event.preventDefault();
  }

  close(): void {
    if (!this.busy) this.dialog.nativeElement.close();
  }

  private focusIfLost(element: Element | null): void {
    // Nowhere, or on the dialog itself after a click on an empty spot
    if ([document.body, this.dialog.nativeElement].includes(document.activeElement as HTMLElement)) (element as HTMLElement | null)?.focus();
  }
}
