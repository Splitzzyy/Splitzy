import { NgTemplateOutlet } from '@angular/common';
import { Component, DestroyRef, OnInit, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { androidAppUrl } from '../../shared/android-app';
import { groupLook } from '../../shared/group-look';
import { TileComponent } from '../../shared/tile.component';
import { SplitzService } from '../services/splitz.service';
import { SignedOutPageComponent } from '../signed-out/signed-out-page.component';
import { InvitePreview } from '../splitz.model';
import { clearPendingInvite, isInviteToken, savePendingInvite } from '../utils/pending-invite.util';

/** /join/:token, the page of a group invite link (#236). Works signed out: it asks to sign in and comes back. */
@Component({
  selector: 'app-join-group',
  imports: [NgTemplateOutlet, RouterLink, SignedOutPageComponent, TileComponent],
  templateUrl: './join-group.component.html'
})
export class JoinGroupComponent implements OnInit {
  state: 'loading' | 'signedOut' | 'preview' | 'error' = 'loading';
  preview: InvitePreview | null = null;
  errorHeading = '';
  errorMessage = '';
  canRetry = false;
  joining = false;
  token = '';
  readonly androidAppUrl = androidAppUrl;
  readonly look = groupLook;
  readonly isAndroid = /Android/i.test(navigator.userAgent);

  private readonly destroyRef = inject(DestroyRef);

  constructor(private route: ActivatedRoute, private router: Router, private splitzService: SplitzService) { }

  ngOnInit(): void {
    this.token = this.route.snapshot.paramMap.get('token') ?? '';
    if (!isInviteToken(this.token)) {
      this.errorHeading = "Can't open this invite";
      this.errorMessage = 'This invite link is not complete. Check it, or ask for a new one.';
      this.state = 'error';
      return;
    }

    savePendingInvite(this.token); // also when signed in: the session may turn out to have ended
    if (this.splitzService.isLoggedIn()) this.loadPreview();
    else this.state = 'signedOut';
  }

  get heading(): string {
    if (this.preview!.alreadyMember) return "You're already in this group";
    return this.preview!.creatorFirstName ? `${this.preview!.creatorFirstName} invited you` : "You're invited to a group";
  }

  get appLink(): string {
    return `splitzy-native://join/${this.token}`;
  }

  loadPreview(): void {
    if (this.offline()) return;
    this.state = 'loading';
    this.splitzService.previewInvite(this.token).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: preview => {
        clearPendingInvite();
        this.preview = preview;
        this.state = 'preview';
      },
      error: error => this.fail(error)
    });
  }

  join(): void {
    if (this.joining || this.offline()) return;
    this.joining = true;
    this.splitzService.joinGroup(this.token).subscribe({
      next: joined => {
        this.splitzService.show(`You joined ${joined.groupName}`, 'success');
        if (!this.destroyRef.destroyed) this.openGroup(joined.groupId); // not if they went elsewhere meanwhile
      },
      error: error => {
        this.joining = false;
        this.fail(error);
      }
    });
  }

  openGroup(groupId: number): void {
    this.router.navigate(['/group', this.splitzService.getUserId(), groupId], { replaceUrl: true });
  }

  private offline(): boolean {
    if (navigator.onLine) return false;
    this.fail(null);
    return true;
  }

  private fail(error: any): void {
    // A code means the API refused the link; anything else may work on another try
    const refused = !!error?.error?.code;
    if (refused) clearPendingInvite();
    this.canRetry = !refused;
    this.errorHeading = !refused ? "Can't open this invite"
      : error.error.code === 'GROUP_FULL' ? "You can't join this group" : "This invite doesn't work any more";
    this.errorMessage = refused ? error.error.message : 'Could not open the invite. Check your connection and try again.';
    this.state = 'error';
  }
}
