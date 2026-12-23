import { CommonModule } from '@angular/common';
import { AfterViewInit, Component, ElementRef, OnDestroy, ViewChild } from '@angular/core';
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
  private subscription?: Subscription;

  constructor(private splitzService: SplitzService) {
    this.toasts$ = this.splitzService.stream;
  }

  // A popover, because an open dialog covers everything else. The one shown last is on top.
  ngAfterViewInit(): void {
    const container = this.container.nativeElement;
    container.showPopover?.();
    this.subscription = this.toasts$.subscribe(() => {
      if (!document.querySelector('dialog:modal')) return;
      container.hidePopover?.();
      container.showPopover?.();
    });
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
