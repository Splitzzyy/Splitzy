import { inject, Injectable } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { map, Observable, of, tap } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { ExpenseDetails } from '../splitz.model';

/**
 * The expenses opened on a page, kept until something changes or the page is left. The page that shows
 * app-expense-details provides it: `providers: [ExpenseDetailsStore]`.
 */
@Injectable()
export class ExpenseDetailsStore {
  private readonly splitzService = inject(SplitzService);
  private readonly kept = new Map<number, ExpenseDetails>();

  constructor() {
    this.splitzService.changed$.pipe(takeUntilDestroyed()).subscribe(() => this.kept.clear());
  }

  get(expenseId: number): Observable<ExpenseDetails> {
    const kept = this.kept.get(expenseId);
    return kept ? of(kept) : this.splitzService.onGetExpenseDetails(expenseId).pipe(
      map(response => response.data as ExpenseDetails), tap(details => this.kept.set(expenseId, details)));
  }
}
