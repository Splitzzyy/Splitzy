import { NgTemplateOutlet } from '@angular/common';
import { Component, DestroyRef, OnInit, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { filter, finalize } from 'rxjs';

import { environment } from '../../../environments/environment';
import { AvatarComponent } from '../../shared/avatar.component';
import { groupLook } from '../../shared/group-look';
import { IconComponent } from '../../shared/icon.component';
import { IconName } from '../../shared/icons';
import { MoneyPipe } from '../../shared/money.pipe';
import { strongColor } from '../../shared/tile.component';
import { ExpenseModalComponent } from '../../splitz/dashboard/expense-modal/expense-modal.component';
import { GroupModalComponent } from '../../splitz/dashboard/group-modal/group-modal.component';
import { DashboardStore } from '../../splitz/services/dashboard.store';
import { SplitzService } from '../../splitz/services/splitz.service';
import { apiErrorMessage } from '../../splitz/utils/api-error.util';

/** The frame around every signed-in page: a sidebar from 1024px, a bottom bar below. */
@Component({
  selector: 'app-main-layout',
  // The two forms are only used in @defer, so they are loaded when first opened
  imports: [AvatarComponent, ExpenseModalComponent, GroupModalComponent, IconComponent, MoneyPipe, NgTemplateOutlet, RouterLink, RouterOutlet],
  templateUrl: './main-layout.component.html',
  styleUrl: './main-layout.component.css'
})
export class MainLayoutComponent implements OnInit {
  readonly store = inject(DashboardStore);
  readonly links: { path: string; icon: IconName; label: string }[] = [
    { path: '/dashboard', icon: 'house', label: 'Home' },
    { path: '/all-groups', icon: 'users', label: 'Groups' },
    { path: '/recent-activity', icon: 'activity', label: 'Activity' }
  ];
  readonly color = (groupName: string) => strongColor(groupLook(groupName));
  private readonly groupForm = viewChild<{ saving: boolean }>('groupForm');
  userId: string | null = null;
  saving = false;
  saveError = '';

  /** What the person asked for; the form itself waits for the groups. */
  readonly open = signal<'expense' | 'group' | null>(null);
  readonly groups = computed(() => this.store.data() && (this.store.data()!.groupWiseSummary ?? []));
  readonly form = computed(() => this.open() !== 'expense' ? this.open()
    : !this.groups() ? null : this.groups()!.length ? 'expense' : 'group');

  private readonly destroyRef = inject(DestroyRef);
  private readonly url = signal('');
  /** Of the group page, otherwise 0 */
  readonly openGroupId = computed(() => Number(/^\/group\/[^/]+\/(\d+)/.exec(this.url())?.[1] ?? 0));

  /** Read each time, so a new name shows at once. */
  get userName(): string | null {
    return localStorage.getItem('userName');
  }

  constructor(
    router: Router,
    private splitzService: SplitzService
  ) {
    this.url.set(router.url);
    router.events.pipe(filter(event => event instanceof NavigationEnd), takeUntilDestroyed()).subscribe(() => {
      this.url.set(router.url);
      if (!this.saving && !this.groupForm()?.saving) this.open.set(null);
    });
    effect(() => {
      if (this.store.failed()) untracked(() => this.showLoadError());
    });
  }

  ngOnInit(): void {
    this.userId = localStorage.getItem('userId');
    this.checkAuthStatus();
    this.store.load();
  }

  checkAuthStatus() {
    // Without a token the first request is refused, and the interceptor gets one with the refresh cookie
    if (environment.bypassAuthOnLocalhost && this.isLocalhost()) {
      const localUserId = localStorage.getItem('userId') || '1';
      this.splitzService.setUserId(Number(localUserId));
      try { this.splitzService.setToken(''); } catch { }
      this.userId = localUserId;
    }
  }

  isLocalhost(): boolean {
    try {
      const host = window?.location?.hostname || '';
      return host === 'localhost' || host === '127.0.0.1' || host === '::1';
    } catch {
      return false;
    }
  }

  current(path: string): 'page' | null {
    return this.url().split(/[?#]/)[0] === path ? 'page' : null;
  }

  reload(): void {
    location.reload();
  }

  addExpense(): void {
    this.saveError = '';
    if (!this.groups()) this.store.load();
    this.open.set(this.groups()?.length === 0 ? 'group' : 'expense');
  }

  /** The store reloads by itself. */
  saveExpense(expense: any): void {
    if (this.saving) return; // a double click, before the button is disabled
    this.saving = true;
    this.saveError = '';
    this.splitzService.onSaveExpense(expense).pipe(finalize(() => this.saving = false)).subscribe({
      next: () => {
        this.open.set(null);
        this.splitzService.show('Expense added', 'success');
      },
      error: error => {
        this.saveError = apiErrorMessage(error, 'Could not add the expense. Please try again.');
        if (error?.error?.code === 'CURRENCY_CHANGED') this.store.load(); // the form then shows the new one
        if (this.destroyRef.destroyed) this.splitzService.show(this.saveError, 'error');
      }
    });
  }

  private showLoadError(): void {
    if (this.groups()) {
      this.splitzService.show('Could not update your balances. The numbers here may be old.', 'error', 5000);
    } else if (this.open() === 'expense') {
      this.open.set(null);
      this.splitzService.show('Could not load your groups. Please try again.', 'error');
    }
  }
}
