import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { Router } from '@angular/router';
import { BehaviorSubject, catchError, finalize, map, Observable, of, shareReplay, skip, Subject, tap } from 'rxjs';
import { environment } from '../../../environments/environment';
import { ActivityItem, AddMembersRequest, Dashboard, GoogleLoginRequest, InviteLink, InvitePreview, JoinedGroup, LoginRequest, LoginResponse, Profile, RegisterRequest, RegisterResponse, ReminderRequest, ResetData, SettleUpRequest, Toast, ToastAction, ToastType } from '../splitz.model';
import { apiErrorMessage } from '../utils/api-error.util';
import { Idempotent } from '../utils/idempotency.util';
import { pendingInviteToken } from '../utils/pending-invite.util';
import { FILLS_PAGE } from './api-availability.service';
import { TokenStorageService } from './token-storage.service';
import { TokenRefreshService } from './token-refresh.service';

@Injectable({
  providedIn: 'root'
})
export class SplitzService {
  private readonly BASE_URL = environment.apiBaseUrl;
  private readonly ENDPOINTS = environment.endpoints;

  private userIdSubject = new BehaviorSubject<string | null>(null);
  private tokenSubject = new BehaviorSubject<string | null>(null);
  private toasts$ = new BehaviorSubject<Toast[]>([]);
  private id = 0;
  private changedSubject = new Subject<void>();

  /** Balances, groups or members changed: sent by every request here that does so, before its answer is handled. */
  readonly changed$ = this.changedSubject.asObservable();
  /** Someone signed in or out in this tab. */
  readonly session$ = this.userIdSubject.pipe(skip(1));

  constructor(
    private http: HttpClient,
    private router: Router,
    private tokenStorageService: TokenStorageService,
    private tokenRefreshService: TokenRefreshService
  ) { }

  login(loginData: LoginRequest): Observable<LoginResponse> {
    return this.http.post<LoginResponse>(`${this.BASE_URL}${this.ENDPOINTS.LOGIN}`, loginData);
  }

  register(registerData: RegisterRequest): Observable<RegisterResponse> {
    return this.http.post<RegisterResponse>(`${this.BASE_URL}${this.ENDPOINTS.REGISTER}`, registerData);
  }

  setUserId(userId: number): void {
    const userIdStr = userId.toString();
    localStorage.setItem('userId', userIdStr);
    this.userIdSubject.next(userIdStr);
  }

  getUserId(): string | null {
    return this.userIdSubject.value || localStorage.getItem('userId');
  }

  setToken(token: string): void {
    const tokenStr = token.toString();
    this.tokenStorageService.setToken(tokenStr);
    this.tokenSubject.next(tokenStr);

    // Start auto-refresh when token is set
    this.tokenRefreshService.startAutoRefresh();
  }

  getToken(): string | null {
    return this.tokenSubject.value || this.tokenStorageService.getToken();
  }

  logout(): void {
    const url = `${this.BASE_URL}${this.ENDPOINTS.LOGOUT}`;
    this.http.post(url, {}).pipe(
      finalize(() => {
        this.clearLocalSession();
      })
    ).subscribe({
      next: () => {
        console.log('Logout API call successful');
      },
      error: (err) => {
        console.error('Logout API call failed, clearing session anyway', err);
        this.clearLocalSession();
      }
    });
  }

  /** Signs out in this browser only, e.g. when the API rejected the refresh token. */
  clearLocalSession(): void {
    // Stop auto-refresh
    this.tokenRefreshService.stopAutoRefresh();

    // Clear localStorage
    localStorage.removeItem('userId');
    localStorage.removeItem('userEmail');
    localStorage.removeItem('userName');
    localStorage.removeItem('googleToken');

    // Clear token from sessionStorage and cookies
    this.tokenStorageService.clearTokenAndCookies();

    // Update subjects
    this.userIdSubject.next(null);
    this.tokenSubject.next(null);

    // An action like Undo belongs to the person who just left
    this.toasts$.next(this.toasts$.value.filter(toast => !toast.action));

    // Navigate to home page after logout
    this.router.navigate(['/welcome']);

    console.log('Local session cleared');
  }

  isLoggedIn(): boolean {
    return !!this.getUserId();
  }

  /** Where signed-in people go: the dashboard, or the group invite they opened before signing in. */
  redirectToDashboard(): void {
    const invite = pendingInviteToken();
    this.router.navigateByUrl(invite ? `/join/${invite}` : '/dashboard', { replaceUrl: true });
  }
  /** Pages read DashboardStore instead, which asks once for all of them. */
  onFetchDashboardData() {
    const url = `${this.BASE_URL}${this.ENDPOINTS.DASHBOARD}`;
    return this.http.get<Dashboard>(url);
  }
  /** fillsPage: when the page has nothing to show without it, see FILLS_PAGE */
  onFetchGroupData(groupId: any, fillsPage = false) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.GROUP}/${groupId}`;
    return this.http.get<any>(url, { context: new HttpContext().set(FILLS_PAGE, fillsPage) });
  }
  private changing<T>(request: Observable<T>): Observable<T> {
    return request.pipe(tap(() => this.changedSubject.next()));
  }

  /** The API does a request with the same key and body once, and answers a repeat with the first result. */
  private postOnce(endpoint: string, { idempotencyKey, ...body }: Idempotent<object>) {
    return this.http.post<any>(`${this.BASE_URL}${endpoint}`, body, { headers: { 'Idempotency-Key': idempotencyKey } });
  }

  onSaveExpense(expense: any) {
    return this.changing(this.postOnce(this.ENDPOINTS.EXPENSE, expense));
  }

  onCreateGroup(group: any) {
    return this.changing(this.postOnce(this.ENDPOINTS.CREATE_GROUP, group));
  }

  /** The newest rows; an older API ignores the limit and sends 10. fillsPage: when the page has nothing to show without it, see FILLS_PAGE */
  getRecentActivity(fillsPage = false, limit = 50) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.RECENT}`;
    return this.http.get<ActivityItem[]>(url, { params: { limit }, context: new HttpContext().set(FILLS_PAGE, fillsPage) });
  }
  handleGoogleSignIn(googleResponse: any): void {
    try {
      // Decode the JWT token to get user information
      const token = googleResponse.credential;
      const base64Url = token.split('.')[1];
      const base64 = base64Url.replace(/-/g, '+').replace(/_/g, '/');
      const jsonPayload = decodeURIComponent(
        atob(base64)
          .split('')
          .map((c: string) => '%' + ('00' + c.charCodeAt(0).toString(16)).slice(-2))
          .join('')
      );
      const userInfo = JSON.parse(jsonPayload);

      // Send Google token to backend for authentication
      const googleLoginRequest: GoogleLoginRequest = {
        idToken: token
      }
      this.onGoogleLogin(googleLoginRequest).subscribe({
        next: (response) => {
          if (response.success == true && response?.data?.id) {
            localStorage.setItem('userEmail', userInfo.email);
            localStorage.setItem('userName', userInfo.name);
            // Store received credentials from backend; starts auto-refresh
            this.setUserId(response.data.id);
            this.setToken(response.data.token);

            this.redirectToDashboard();
          }
          else {
            this.router.navigate(['/login']);
          }
        },
        error: (error) => {
          console.error('Error Google Login:', error);
          this.show(apiErrorMessage(error, 'Google sign-in failed. Please try again.'), 'error');
        }
      })
    } catch (error) {
      console.error('Error processing Google Sign-In:', error);
      this.show('Google sign-in failed. Please try again.', 'error');
    }
  }
  onGoogleLogin(request: GoogleLoginRequest) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.GOOGLELOGIN}`;
    return this.http.post<any>(url, request)
  }

  forgotPassword(email: string): Observable<any> {
    const url = `${this.BASE_URL}${this.ENDPOINTS.FORGOTPASS}`;
    return this.http.post<any>(url, { email });
  }

  setupPassword(resetData: ResetData): Observable<any> {
    const url = `${this.BASE_URL}${this.ENDPOINTS.SETUPPASS}`;
    return this.http.post<any>(url, resetData);
  }
  onSettleExpense(request: Idempotent<SettleUpRequest>) {
    return this.changing(this.postOnce(this.ENDPOINTS.SETTLEUP, request));
  }
  /** Takes a recorded payment back. Not in environment.endpoints, see GROUP_API */
  onTakeBackSettlement(settlementId: number) {
    return this.changing(this.http.delete<any>(`${this.BASE_URL}/api/Settleup/${settlementId}`));
  }
  /** The group whose balances changed after the settle-up form was closed, e.g. by Undo: whoever shows them reloads. */
  readonly paymentChanged = new Subject<number>();

  onAddMemeber(request: AddMembersRequest) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.ADDUSERTOGROUP}/${request.groupId}`;
    return this.changing(this.http.post<any>(url, request));
  }

  onDeleteGroup(groupId: number): Observable<any> {
    const url = `${this.BASE_URL}${this.ENDPOINTS.DELETE_GROUP}/${groupId}`;
    return this.changing(this.http.delete<any>(url));
  }

  // #236. Not in environment.endpoints: production gets that file from a deploy secret, which would lack them.
  private readonly GROUP_API = `${this.BASE_URL}/api/Group`;

  getInviteLink(groupId: number): Observable<InviteLink> {
    return this.http.post<InviteLink>(`${this.GROUP_API}/${groupId}/invite-link`, {});
  }

  resetInviteLink(groupId: number): Observable<InviteLink> {
    return this.http.post<InviteLink>(`${this.GROUP_API}/${groupId}/invite-link/reset`, {});
  }

  disableInviteLink(groupId: number): Observable<InviteLink> {
    return this.http.delete<InviteLink>(`${this.GROUP_API}/${groupId}/invite-link`);
  }

  previewInvite(token: string): Observable<InvitePreview> {
    return this.http.post<InvitePreview>(`${this.GROUP_API}/join/preview`, { token });
  }

  joinGroup(token: string): Observable<JoinedGroup> {
    return this.changing(this.http.post<JoinedGroup>(`${this.GROUP_API}/join`, { token }));
  }

  leaveGroup(groupId: number): Observable<any> {
    return this.changing(this.http.post<any>(`${this.GROUP_API}/${groupId}/leave`, {}));
  }

  removeMember(groupId: number, userId: number): Observable<any> {
    return this.changing(this.http.delete<any>(`${this.GROUP_API}/${groupId}/members/${userId}`));
  }

  private readonly USER_API = `${this.BASE_URL}/api/User`; // not in environment.endpoints either, see GROUP_API

  getProfile(): Observable<Profile> {
    return this.http.get<Profile>(`${this.USER_API}/me`);
  }

  updateProfile(name: string): Observable<Profile> {
    return this.http.put<Profile>(`${this.USER_API}/me`, { name });
  }

  /** Ends every other session; the answer holds a new one for this browser, stored here. */
  changePassword(currentPassword: string, newPassword: string): Observable<LoginResponse> {
    return this.tokenRefreshService.replaceSession(
      this.http.post<LoginResponse>(`${this.USER_API}/change-password`, { currentPassword, newPassword })
        .pipe(tap(session => this.setToken(session.data.token))));
  }

  deleteAccount(confirmation: { password: string } | { confirmEmail: string }): Observable<any> {
    return this.http.post<any>(`${this.USER_API}/delete-account`, confirmation);
  }

  onDeleteExpense(expenseId: number): Observable<any> {
    const url = `${this.BASE_URL}${this.ENDPOINTS.DELETE_EXPENSE}/${expenseId}`;
    return this.changing(this.http.delete<any>(url));
  }

  get stream() {
    return this.toasts$.asObservable();
  }

  /** Without a duration it stays 2.5 seconds, an error 5, with an action 8. */
  show(message: string, type: ToastType = 'info', duration?: number, action?: ToastAction) {
    const toast: Toast = { id: ++this.id, message, type, duration: duration ?? (action ? 8000 : type === 'error' ? 5000 : 2500), action };
    this.toasts$.next([...this.toasts$.value, toast]);
    this.releaseToast(toast);
  }

  /** Keeps a toast on the screen until releaseToast, which gives it its full time again. */
  holdToast(toast: Toast) {
    clearTimeout(toast.timer);
  }

  releaseToast(toast: Toast) {
    clearTimeout(toast.timer);
    toast.timer = setTimeout(() => this.dismiss(toast.id), toast.duration);
  }

  /** False when it was gone already. */
  dismiss(id: number): boolean {
    const toasts = this.toasts$.value;
    const rest = toasts.filter(t => t.id !== id);
    this.toasts$.next(rest);
    return rest.length < toasts.length;
  }
  verifyEmail(token: string): Observable<any> {
    const url = `${this.BASE_URL}${this.ENDPOINTS.VERIFY_EMAIL}`;
    return this.http.post<any>(url, { token });
  }

  resendVerificationEmail(email: string): Observable<any> {
    const url = `${this.BASE_URL}${this.ENDPOINTS.RESEND_VERIFICATION}`;
    return this.http.post<any>(url, { email });
  }

  getExpenseIcon(expenseName: string): string {
    const name = expenseName.toLowerCase();
    if (name.includes('dinner') || name.includes('food') || name.includes('lunch') || name.includes('breakfast') || name.includes('snack') || name.includes('restaurant') || name.includes('zomato') || name.includes('swiggy')) {
      return 'fas fa-utensils';
    }
    if (name.includes('grocery') || name.includes('vegetable') || name.includes('sabji') || name.includes('chawal') || name.includes('milk') || name.includes('fruit') || name.includes('market') || name.includes('blinkit') || name.includes('zepto')) {
      return 'fas fa-shopping-basket';
    }
    if (name.includes('uber') || name.includes('ola') || name.includes('taxi') || name.includes('cab') || name.includes('fuel') || name.includes('petrol') || name.includes('gas') || name.includes('train') || name.includes('flight') || name.includes('bus')) {
      return 'fas fa-car';
    }
    if (name.includes('hotel') || name.includes('booking') || name.includes('rent') || name.includes('airbnb') || name.includes('stay')) {
      return 'fas fa-bed';
    }
    if (name.includes('ticket') || name.includes('movie') || name.includes('cinema') || name.includes('show') || name.includes('netflix') || name.includes('subscription') || name.includes('game')) {
      return 'fas fa-film';
    }
    if (name.includes('wifi') || name.includes('internet') || name.includes('broadband') || name.includes('bill') || name.includes('electricity') || name.includes('recharge') || name.includes('mobile')) {
      return 'fas fa-bolt';
    }
    if (name.includes('amazon') || name.includes('flipkart') || name.includes('myntra') || name.includes('cloth') || name.includes('shoe') || name.includes('gratter') || name.includes('shopping')) {
      return 'fas fa-shopping-bag';
    }
    if (name.includes('medicine') || name.includes('doctor') || name.includes('pharmacy') || name.includes('hospital') || name.includes('checkup')) {
      return 'fas fa-briefcase-medical';
    }
    if (name.includes('beer') || name.includes('alcohol') || name.includes('wine') || name.includes('party') || name.includes('bar') || name.includes('drink')) {
      return 'fas fa-glass-cheers';
    }
    return 'fas fa-receipt';
  }

  sendReminder(reminderData: ReminderRequest): Observable<any> {
    const url = `${this.BASE_URL}${this.ENDPOINTS.REMIND}`;
    return this.http.post<any>(url, reminderData);
  }

  onUpdateExpense(expense: any) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.UPDATE_EXPENSE}`;
    return this.changing(this.http.put<any>(url, expense));
  }

  onGetExpenseDetails(expenseId: number) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.GET_EXPENSE_DETAILS}/${expenseId}`;
    return this.http.get<any>(url);
  }

  private multiplePayers$?: Observable<boolean>;

  /**
   * Whether the API accepts several payers (#187), asked once per page load. False on an older API (it would
   * ignore `payments` and save a single payer) or on any error.
   */
  supportsMultiplePayers(): Observable<boolean> {
    return this.multiplePayers$ ??= this.http.get<any>(`${this.BASE_URL}${this.ENDPOINTS.GET_EXPENSE_DETAILS}/capabilities`).pipe(
      map(capabilities => capabilities?.multiplePayers === true),
      catchError(() => of(false)),
      shareReplay(1)
    );
  }
}
