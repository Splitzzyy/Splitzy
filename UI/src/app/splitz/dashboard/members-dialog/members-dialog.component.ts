import { DatePipe } from '@angular/common';
import { ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Input, OnChanges, OnInit, Output, ViewChild, inject, numberAttribute } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { finalize, Observable } from 'rxjs';
import { AvatarComponent } from '../../../shared/avatar.component';
import { DialogComponent } from '../../../shared/dialog.component';
import { groupLook } from '../../../shared/group-look';
import { IconComponent } from '../../../shared/icon.component';
import { TileComponent } from '../../../shared/tile.component';
import { currencyName, MoneyPipe } from '../../../shared/money.pipe';
import { SplitzService } from '../../services/splitz.service';
import { InviteLink } from '../../splitz.model';
import { apiErrorMessage } from '../../utils/api-error.util';
import { ChangeCurrencyComponent } from '../groups/change-currency.component';
import { RenameGroupComponent } from './rename-group.component';
import { expensesCsv, ExportedExpense } from '../../utils/expenses-csv.util';

interface Member {
  memberId: number;
  memberName: string;
  memberEmail: string;
  /** False for someone invited by email who hasn't signed up. Missing in an older API. */
  isRegistered?: boolean;
}

/** What this dialog reads of GetGroupOverview, loaded without a limit: the export has all expenses. */
export interface MembersOverview {
  groupId: number;
  name: string;
  /** Missing in an older API */
  currency?: string;
  /** The person may change it, and nothing was ever added */
  canChangeCurrency?: boolean;
  members: Member[];
  expenses?: ExportedExpense[];
  /** Below 0 the person owes money. */
  userSummaries?: { userId: number; name: string; balance: number }[];
  canDelete?: boolean;
  /** Undefined in an API that can't rename (#284) */
  canRename?: boolean;
  /** Only the creator can. Undefined in an API without invite links, leaving and removing (#236). */
  canRemoveMembers?: boolean;
}

interface Question {
  title: string;
  text: string;
  no: string;
  yes?: string;
  /** What "yes" sends. Without it "yes" shows the balances. */
  request?: () => Observable<any>;
  done?: (answer: any) => void;
  /** The title when the server refuses */
  refused?: string;
}

/** Everything about a group's people (#268): invite link, adding, removing, leaving, export, renaming and deleting the group. */
@Component({
  selector: 'app-members-dialog',
  imports: [AvatarComponent, ChangeCurrencyComponent, DatePipe, DialogComponent, IconComponent, RenameGroupComponent, TileComponent],
  templateUrl: './members-dialog.component.html'
})
export class MembersDialogComponent implements OnInit, OnChanges {
  @Input({ required: true }) overview!: MembersOverview;
  @Input({ required: true, transform: numberAttribute }) currentUserId!: number;
  @Output() close = new EventEmitter<void>();
  /** The group was renamed, members were added or removed, or the server refused something because the overview is out of date: load it again. */
  @Output() changed = new EventEmitter<void>();
  /** Sent together with (close). */
  @Output() showBalances = new EventEmitter<void>();

  @ViewChild('linkTitle') private linkTitle?: ElementRef<HTMLElement>;
  @ViewChild('membersTitle') private membersTitle?: ElementRef<HTMLElement>;
  @ViewChild('safe') private safe?: ElementRef<HTMLElement>;

  members: Member[] = [];

  link: InviteLink | null = null;
  loadingLink = false;
  linkError = '';
  copied = false;
  readonly canShare = typeof navigator.share === 'function';

  email = '';
  adding = false;
  emailError = '';
  added = '';

  renaming = false;
  changingCurrency = false;
  readonly currencyName = currencyName;

  question: Question | null = null;
  sending = false;
  questionError = '';

  private destroyed = false;
  private readonly destroyRef = inject(DestroyRef);
  private readonly splitzService = inject(SplitzService);
  private readonly router = inject(Router);
  private readonly changeDetector = inject(ChangeDetectorRef);

  constructor() {
    this.destroyRef.onDestroy(() => this.destroyed = true);
  }

  ngOnChanges(): void {
    const isMe = (member: Member) => member.memberId === this.currentUserId;
    this.members = [...this.overview.members].sort((a, b) => +isMe(b) - +isMe(a));
  }

  ngOnInit(): void {
    if (this.hasInviteLink) this.loadLink();
  }

  get look() {
    return groupLook(this.overview.name);
  }

  get hasInviteLink(): boolean {
    return this.overview.canRemoveMembers !== undefined;
  }

  /** Everyone but the creator. In an old group without a recorded creator everyone can leave and delete it. */
  get canLeave(): boolean {
    return this.overview.canRemoveMembers === false && this.members.length > 1;
  }

  get canDelete(): boolean {
    return this.overview.canDelete !== false; // an API without canDelete lets every member
  }

  // ---------- invite link ----------

  /** The first request, and "Create a new link" after it was turned off */
  loadLink(request = this.splitzService.getInviteLink(this.overview.groupId)): void {
    if (this.loadingLink) return;
    this.linkError = '';
    this.loadingLink = true;
    request.pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.loadingLink = false)).subscribe({
      next: link => this.showLink(link),
      error: error => this.linkError = this.reason(error)
    });
  }

  createLink(): void {
    this.loadLink(this.splitzService.resetInviteLink(this.overview.groupId));
  }

  private showLink(link: InviteLink): void {
    this.link = link;
    this.copied = false;
    this.linkError = '';
    this.keepFocus(() => this.linkTitle);
  }

  async copy(field: HTMLInputElement): Promise<void> {
    this.linkError = '';
    try {
      await navigator.clipboard.writeText(this.link!.url!);
      this.copied = true;
    } catch {
      field.focus();
      field.select();
      this.linkError = 'Could not copy. The link is selected, so you can copy it yourself.';
    }
  }

  async share(): Promise<void> {
    try {
      await navigator.share({ title: 'Splitzy', text: `Join "${this.overview.name}" on Splitzy`, url: this.link!.url! });
    } catch { /* closed without sharing */ }
  }

  askReset(): void {
    this.ask({
      title: 'Reset the invite link?', text: 'The current link stops working and you get a new one.', no: 'Keep it', yes: 'Reset link',
      refused: "The link can't be reset",
      request: () => this.splitzService.resetInviteLink(this.overview.groupId), done: link => this.showLink(link)
    });
  }

  askTurnOff(): void {
    this.ask({
      title: 'Turn off the invite link?', text: 'The current link stops working.', no: 'Keep it', yes: 'Turn off',
      refused: "The link can't be turned off",
      request: () => this.splitzService.disableInviteLink(this.overview.groupId), done: link => this.showLink(link)
    });
  }

  // ---------- members ----------

  add(): void {
    if (this.adding) return;
    const email = this.email.trim();
    this.added = '';
    this.emailError = !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email) ? 'Enter a full email address.'
      : this.members.some(m => m.memberEmail?.toLowerCase() === email.toLowerCase()) ? 'This person is already in the group.' : '';
    if (this.emailError) return;

    this.adding = true;
    this.changeDetector.detectChanges(); // busy before the next key: Escape would still close the dialog
    this.splitzService.onAddMemeber({ groupId: this.overview.groupId, userEmails: [email] })
      .pipe(finalize(() => this.adding = false)).subscribe({
        next: answer => {
          for (const user of answer?.addedUsers ?? []) {
            this.members.push({ memberId: user.userId, memberName: user.name, memberEmail: user.email, isRegistered: user.isRegistered });
          }
          this.added = answer?.invitedEmails?.length
            ? `${email} is added, and sees the group after signing up with this address.`
            : `${answer?.addedUsers?.[0]?.name ?? email} is in the group now.`;
          this.email = '';
          this.changed.emit();
        },
        error: error => {
          this.emailError = this.reason(error);
          this.showIfLeft(this.emailError);
          if (this.isRefusal(error)) this.changed.emit(); // e.g. someone else added them already
        }
      });
  }

  canRemove(member: Member): boolean {
    return !!this.overview.canRemoveMembers && member.memberId !== this.currentUserId;
  }

  askRemove({ memberId, memberName: name }: Member): void {
    const balance = this.balanceOf(memberId);
    const refused = `${name} can't be removed yet`;
    if (balance) {
      this.ask(this.unsettled(refused, `${name} ${balance < 0 ? 'still owes' : 'is still owed'} ${this.money(balance)} here. Settle that first.`));
      return;
    }
    const comeBack = this.link?.enabled === false ? '' : ' They can join again with the invite link until it expires or you reset it.';
    this.ask({
      title: `Remove ${name}?`, text: `They stop seeing this group. Past expenses stay.${comeBack}`, no: 'Keep them', yes: 'Remove', refused,
      request: () => this.splitzService.removeMember(this.overview.groupId, memberId),
      done: () => {
        this.members = this.members.filter(m => m.memberId !== memberId);
        this.splitzService.show('Member removed', 'success');
        this.changed.emit();
        this.keepFocus(() => this.membersTitle);
      }
    });
  }

  // ---------- the group ----------

  exportCsv(): void {
    const url = URL.createObjectURL(new Blob([expensesCsv(this.overview.expenses ?? [], this.overview.currency)], { type: 'text/csv;charset=utf-8;' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `${this.overview.name}_Expenses.csv`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000); // after the download has started
  }

  askLeave(): void {
    const balance = this.balanceOf(this.currentUserId);
    const refused = "You can't leave yet";
    this.ask(balance
      ? this.unsettled(refused, `You ${balance < 0 ? 'still owe' : 'are still owed'} ${this.money(balance)} here. Settle that first.`)
      : {
        title: `Leave ${this.overview.name}?`, text: "You won't see its expenses any more.", no: 'Stay', yes: 'Leave group', refused,
        request: () => this.splitzService.leaveGroup(this.overview.groupId), done: () => this.goHome('You left the group')
      });
  }

  askDelete(): void {
    const { name, groupId } = this.overview;
    const refused = `${name} can't be deleted yet`;
    const owing = (this.overview.userSummaries ?? []).filter(s => s.balance < 0);
    if (owing.length) {
      const me = owing.some(s => s.userId === this.currentUserId);
      const names = owing.filter(s => s.userId !== this.currentUserId).map(s => s.name);
      if (me) names.unshift('You');
      if (names.length > 3) names.splice(2, names.length, `${names.length - 2} others`);
      const one = owing.length === 1;
      this.ask(this.unsettled(refused, `${new Intl.ListFormat('en-GB').format(names)} ${one && !me ? 'still owes' : 'still owe'} money. `
        + `Settle ${me ? 'your' : 'their'} ${one ? 'balance' : 'balances'} first.`));
      return;
    }
    this.ask({
      title: `Delete ${name}?`, text: "It goes away for everyone. You can restore it from Activity for 30 days.", no: 'Keep it', yes: 'Delete group', refused,
      request: () => this.splitzService.onDeleteGroup(groupId), done: () => this.goHome('Group deleted')
    });
  }

  private goHome(message: string): void {
    this.splitzService.show(message, 'success');
    if (!this.destroyed) this.router.navigate(['/dashboard']); // the message matters anywhere, the navigation only here
  }

  private money(amount: number): string {
    return new MoneyPipe().transform(Math.abs(amount), this.overview.currency);
  }

  private balanceOf(userId: number): number {
    return this.overview.userSummaries?.find(s => s.userId === userId)?.balance ?? 0;
  }

  // ---------- questions ----------

  private ask(question: Question): void {
    this.questionError = '';
    this.question = question;
  }

  private unsettled(title: string, text: string): Question {
    return { title, text, no: 'OK', yes: 'See balances' };
  }

  confirm(question: Question): void {
    const { request, done, refused } = question;
    if (this.sending) return;
    if (!request) {
      this.showBalances.emit();
      this.close.emit();
      return;
    }
    this.sending = true;
    this.questionError = '';
    this.changeDetector.detectChanges(); // as in add()
    request().pipe(finalize(() => this.sending = false)).subscribe({
      next: answer => {
        this.question = null;
        done!(answer);
      },
      error: error => {
        const reason = this.reason(error);
        this.showIfLeft(reason);
        if (!this.isRefusal(error)) {
          this.question = question; // it may have been closed in the moment before it was busy
          this.questionError = reason;
          return;
        }
        // Deleting a group with open balances is a 400 without a code
        const balances = error.error?.code === 'BALANCE_NOT_SETTLED' || error.status === 400;
        this.question = { title: refused!, text: '', no: 'OK', yes: balances ? 'See balances' : undefined };
        this.questionError = reason;
        this.changed.emit();
        setTimeout(() => this.safe?.nativeElement.focus());
      }
    });
  }

  /** The server understood and said no: asking again gives the same answer. */
  private isRefusal({ status }: { status?: number }): boolean {
    return !!status && status >= 400 && status < 500 && ![401, 408, 429].includes(status);
  }

  private showIfLeft(reason: string): void {
    if (this.destroyed) this.splitzService.show(reason, 'error', 5000);
  }

  private reason(error: any): string {
    return apiErrorMessage(error, navigator.onLine ? 'Something went wrong. Please try again.' : 'You are offline. Try again when you are connected.');
  }

  /** The button that was pressed is gone: the next Tab goes on from the title of its section. */
  private keepFocus(title: () => ElementRef<HTMLElement> | undefined): void {
    setTimeout(() => {
      if (!document.activeElement?.closest('dialog *')) title()?.nativeElement.focus();
    });
  }
}
