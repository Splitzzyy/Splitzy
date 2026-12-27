import { CommonModule } from '@angular/common';
import { afterNextRender, AfterViewInit, Component, ElementRef, inject, Injector, OnDestroy, ViewChild } from '@angular/core';
import { Observable, Subscription } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { Toast } from '../splitz.model';

@Component({
  selector: 'app-toast',
  imports: [CommonModule],
  templateUrl: './toast.component.html',
  styleUrl: './toast.component.css',
})
export class ToastComponent implements AfterViewInit, OnDestroy {
  @ViewChild('container') container!: ElementRef<HTMLElement>;
  toasts$!: Observable<Toast[]>;
  readonly icons = {
    success: 'M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0M16 9l-5.5 5.5L8 12',
    error: 'M18 6 6 18M6 6l12 12',
    info: 'M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0M12 16v-4M12 8h.01'
  };
  private subscription?: Subscription;
  private readonly injector = inject(Injector);

  constructor(private splitzService: SplitzService) {
    this.toasts$ = this.splitzService.stream;
  }

  // A popover, because an open dialog covers everything else. The one shown last is on top.
  ngAfterViewInit(): void {
    const container = this.container.nativeElement;
    container.showPopover?.();
    let newest = 0;
    this.subscription = this.toasts$.subscribe(toasts => {
      const last = toasts.at(-1);
      if (!last || last.id <= newest) return; // only one left
      newest = last.id;
      if (last.action) afterNextRender(() => this.followFocus(), { injector: this.injector });
      if (!document.querySelector('dialog:modal')) return;
      container.hidePopover?.();
      container.showPopover?.();
    });
  }

  /**
   * After the render, when a closed dialog has given the focus back: with that element as the source, the next Tab goes
   * to the toast's button instead of through the rest of the page.
   */
  private followFocus(): void {
    const source = document.activeElement;
    const container = this.container.nativeElement as { hidePopover?(): void; showPopover?(options?: object): void };
    if (!source || source === document.body) return;
    container.hidePopover?.();
    container.showPopover?.({ source });
  }

  ngOnDestroy(): void {
    this.subscription?.unsubscribe();
  }

  runAction(toast: Toast): void {
    if (this.dismiss(toast)) toast.action!.run();
  }

  dismiss(toast: Toast): boolean {
    return this.splitzService.dismiss(toast.id);
  }

  hold(toast: Toast): void {
    this.splitzService.holdToast(toast);
  }

  /** The pointer or the focus left; the other one may still be there, or the focus only went to the next button. */
  release(toast: Toast, event: MouseEvent | FocusEvent): void {
    const element = event.currentTarget as HTMLElement;
    if (element.matches(':hover') || [document.activeElement, event.relatedTarget as Node | null].some(node => element.contains(node))) return;
    this.splitzService.releaseToast(toast);
  }
}
