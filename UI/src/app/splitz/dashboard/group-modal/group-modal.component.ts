import { Component, ElementRef, EventEmitter, inject, OnDestroy, Output, ViewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { Observable, catchError, map, of, switchMap } from 'rxjs';
import { AvatarComponent } from '../../../shared/avatar.component';
import { DialogComponent } from '../../../shared/dialog.component';
import { IconComponent } from '../../../shared/icon.component';
import { currencyName } from '../../../shared/money.pipe';
import { DashboardStore } from '../../services/dashboard.store';
import { SplitzService } from '../../services/splitz.service';
import { KnownPerson } from '../../splitz.model';
import { apiErrorMessage } from '../../utils/api-error.util';
import { IdempotencyKeys } from '../../utils/idempotency.util';

const MAX_EMAILS = 50; // of the API, for one request
const MAX_LENGTH = 150; // of an address, also of the API
const MAX_SUGGESTIONS = 6;
const MIN_TYPED = 3;
const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
/** Also the characters around an address copied from a mail: "Riya" <riya@example.com> */
const addresses = (text: string) => text.split(/[\s,;<>"]+/).filter(Boolean);

/** Creates a group and opens it. It saves by itself; the parent only removes it on (close). */
@Component({
  selector: 'app-group-modal',
  imports: [AvatarComponent, DialogComponent, IconComponent],
  templateUrl: './group-modal.component.html'
})
export class GroupModalComponent implements OnDestroy {
  @Output() close = new EventEmitter<void>();
  @ViewChild('emailField') private emailField!: ElementRef<HTMLInputElement>;

  readonly userId = localStorage.getItem('userId');
  readonly userName = localStorage.getItem('userName');
  private readonly ownEmail = localStorage.getItem('userEmail') ?? '';

  private readonly store = inject(DashboardStore);
  readonly currencyName = currencyName;

  groupName = '';
  /** Empty until the person picks another one than the API suggests */
  private picked = '';
  /** Typed, but not on the list yet */
  email = '';
  emailError = '';
  userEmails: string[] = [];
  saving = false;
  error = '';
  /** From the person's other groups; empty until they are loaded, and if they can't be */
  people: KnownPerson[] = [];

  private readonly idempotencyKeys = new IdempotencyKeys();
  private destroyed = false;

  constructor(
    private splitzService: SplitzService,
    private router: Router
  ) {
    splitzService.getPeople().pipe(takeUntilDestroyed()).subscribe(people => this.people = people.sort((a, b) => a.name.localeCompare(b.name)));
  }

  ngOnDestroy(): void { this.destroyed = true; }

  /** To choose from. With only one there is nothing to ask. */
  get currencies(): string[] {
    const allowed = this.store.data()?.newGroupCurrencies ?? [];
    return allowed.length > 1 ? allowed : [];
  }

  get currency(): string | undefined {
    return this.picked || this.store.data()?.newGroupCurrency;
  }

  set currency(currency: string) {
    this.picked = currency;
  }

  /** Puts the addresses of the field on the list. What can't be added stays in the field, with the reason next to it. */
  add(): void {
    const typed = addresses(this.email);
    const wrong: string[] = [];
    const tooMany: string[] = [];
    const nothingNew = typed.length > 0 && typed.every(email => this.isListed(email));
    for (const email of typed) {
      if (this.isListed(email)) continue;
      (!EMAIL.test(email) || email.length > MAX_LENGTH ? wrong : this.userEmails.length < MAX_EMAILS ? this.userEmails : tooMany).push(email);
    }
    this.email = (nothingNew ? typed : [...wrong, ...tooMany]).join(', ');
    this.emailError = nothingNew ? 'Already on the list'
      : wrong.some(email => email.length > MAX_LENGTH) ? `An email address can have at most ${MAX_LENGTH} characters`
      : wrong.length || !typed.length ? 'Enter a full email address'
        : tooMany.length ? `You can add at most ${MAX_EMAILS} addresses. Invite the others with the group's link.` : '';
  }

  /** From the third character on: who is not on the list yet, and has them in the name or address */
  get suggestions(): KnownPerson[] {
    const typed = this.email.trim().toLowerCase();
    if (typed.length < MIN_TYPED) return [];
    return this.people.filter(({ name, email }) => !this.isListed(email) && `${name} ${email}`.toLowerCase().includes(typed)).slice(0, MAX_SUGGESTIONS);
  }

  suggest({ email }: KnownPerson): void {
    this.email = email;
    this.add();
  }

  known(email: string): KnownPerson | undefined {
    return this.people.find(person => person.email.toLowerCase() === email.toLowerCase());
  }

  private isListed(email: string): boolean {
    return [this.ownEmail, ...this.userEmails].some(listed => listed.toLowerCase() === email.toLowerCase());
  }

  /** Several addresses are added at once. The field itself would drop the line breaks between them. */
  paste(event: ClipboardEvent, field: HTMLInputElement): void {
    const pasted = event.clipboardData?.getData('text/plain') ?? '';
    if (addresses(pasted).length < 2) return;
    event.preventDefault();
    this.email = field.value.slice(0, field.selectionStart!) + pasted + field.value.slice(field.selectionEnd!);
    this.add();
  }

  save(): void {
    const groupName = this.groupName.trim();
    if (this.saving || !groupName) return;
    if (addresses(this.email).some(email => !this.isListed(email))) {
      this.add();
      if (this.emailError) return this.emailField.nativeElement.focus();
    }
    this.email = this.emailError = this.error = '';
    this.saving = true;
    this.splitzService.onCreateGroup(this.idempotencyKeys.addTo({ groupName, userEmails: this.userEmails, ...this.currencies.length && { currency: this.currency } })).pipe(
      switchMap(created => created?.groupId ? of(created.groupId) : this.findId(groupName))
    ).subscribe({
      next: groupId => {
        this.saving = false;
        this.close.emit();
        this.splitzService.show('Group created', 'success');
        if (groupId && !this.destroyed) this.router.navigate(['/group', this.userId, groupId]);
      },
      error: error => {
        this.saving = false;
        if (this.destroyed) this.splitzService.show(apiErrorMessage(error, "The group wasn't confirmed. Check your groups."), 'error', 5000);
        else this.error = apiErrorMessage(error, "The group wasn't confirmed. Try again, it won't be created twice.");
      }
    });
  }

  /** For an answer without the id: the newest group of that name */
  private findId(groupName: string): Observable<number | undefined> {
    return this.splitzService.onFetchDashboardData().pipe(
      map(({ groupWiseSummary }) => groupWiseSummary.filter(group => group.groupName === groupName).map(group => group.groupId).sort((a, b) => b - a)[0]),
      catchError(() => of(undefined))
    );
  }
}
