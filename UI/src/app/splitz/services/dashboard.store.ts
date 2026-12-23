import { Injectable, inject, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { Dashboard } from '../splitz.model';
import { SplitzService } from './splitz.service';

/**
 * Balances and groups of the signed-in person, shared by the frame, Home and Groups. Loads itself again after every
 * change sent through SplitzService (changed$), and forgets everything when the session ends or another one starts.
 */
@Injectable({ providedIn: 'root' })
export class DashboardStore {
  private readonly splitzService = inject(SplitzService);
  private readonly answer = signal<Dashboard | null>(null);
  private readonly error = signal(false);
  private request?: Subscription;

  /** Null until the first answer. During a later request, or when one fails, the last answer stays. */
  readonly data = this.answer.asReadonly();
  /** The last request failed. */
  readonly failed = this.error.asReadonly();

  constructor() {
    this.splitzService.session$.subscribe(() => this.clear());
    this.splitzService.changed$.subscribe(() => {
      if (this.request) this.reload(); // not when the answer comes after logging out
    });
    // Also when an Undo has no answer: it may have worked. After one that did, this joins the request sent above.
    this.splitzService.paymentChanged.subscribe(() => {
      if (this.request) this.load();
    });
  }

  /** For a page that opens: joins the request that is running, otherwise sends one. */
  load(): void {
    if (!this.request || this.request.closed) this.reload();
  }

  /** Always a new request: one that is running may have been answered before the change. */
  private reload(): void {
    this.request?.unsubscribe();
    this.error.set(false);
    this.request = this.splitzService.onFetchDashboardData().subscribe({
      next: data => {
        localStorage.setItem('userName', data.userName); // the sidebar's name; Google's may differ from the profile's
        this.answer.set(data);
      },
      error: () => this.error.set(true)
    });
  }

  private clear(): void {
    this.request?.unsubscribe();
    this.request = undefined;
    this.error.set(false);
    this.answer.set(null);
  }
}
