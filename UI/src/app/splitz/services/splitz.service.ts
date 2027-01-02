import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { Router } from '@angular/router';
import { BehaviorSubject, catchError, finalize, map, Observable, of, shareReplay, skip, Subject, tap } from 'rxjs';
import { environment } from '../../../environments/environment';
import { ActivityItem, AddMembersRequest, Dashboard, ExpenseEvent, GoogleLoginRequest, InviteLink, InvitePreview, JoinedGroup, KnownPerson, LoginRequest, LoginResponse, Profile, RegisterRequest, RegisterResponse, ReminderRequest, ResetData, SettlePersonRequest, SettleUpRequest, Toast, ToastAction, ToastType } from '../splitz.model';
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
      error: (err) => {
        console.error(`Logout API call failed with status ${err?.status}, clearing session anyway`);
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

    // Clear token from localStorage and cookies
    this.tokenStorageService.clearTokenAndCookies();

    // Update subjects
    this.userIdSubject.next(null);
    this.tokenSubject.next(null);

    // An action like Undo belongs to the person who just left
    this.toasts$.next(this.toasts$.value.filter(toast => !toast.action));

    // Navigate to home page after logout
    this.router.navigate(['/welcome']);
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
  private sendOnce(method: 'POST' | 'PUT', endpoint: string, { idempotencyKey, ...body }: Idempotent<object>) {
    return this.http.request<any>(method, `${this.BASE_URL}${endpoint}`, { body, headers: { 'Idempotency-Key': idempotencyKey } });
  }

  onSaveExpense(expense: any) {
    return this.changing(this.sendOnce('POST', this.ENDPOINTS.EXPENSE, expense));
  }

  /** The person and everyone they share a group with. Only for suggestions: nobody when it fails. */
  getPeople() {
    return this.http.get<KnownPerson[]>(`${this.USER_API}/GetAllUsers`).pipe(catchError(() => of([])));
  }

  onCreateGroup(group: any) {
    return this.changing(this.sendOnce('POST', this.ENDPOINTS.CREATE_GROUP, group));
  }

  /**
   * The newest rows, or with the `next` of a row the ones after it; an older API ignores both and sends the newest 10.
   * fillsPage: when the page has nothing to show without it, see FILLS_PAGE
   */
  getRecentActivity(fillsPage = false, limit = 50, before?: string | null) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.RECENT}`;
    return this.http.get<ActivityItem[]>(url, { params: { limit, ...before && { before } }, context: new HttpContext().set(FILLS_PAGE, fillsPage) });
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
          console.error(`Google sign-in failed with status ${error?.status}`);
          this.show(apiErrorMessage(error, 'Google sign-in failed. Please try again.'), 'error');
        }
      })
    } catch {
      console.error('Google sent something that is not a token'); // not the error: it quotes from it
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
    return this.changing(this.sendOnce('POST', this.ENDPOINTS.SETTLEUP, request));
  }
  /** Takes a recorded payment back. Not in environment.endpoints, see GROUP_API */
  onTakeBackSettlement(settlementId: number) {
    return this.changing(this.http.delete<any>(`${this.BASE_URL}/api/Settleup/${settlementId}`));
  }
  /** Records the full debt of every group shared with a person, or nothing. 409 with BALANCE_CHANGED when `amount` is outdated */
  onSettlePerson(request: Idempotent<SettlePersonRequest>) {
    return this.changing(this.sendOnce('POST', '/api/Settleup/settle-person', request));
  }
  /** Takes back all payments of onSettlePerson, or none */
  onTakeBackSettlements(request: Idempotent<{ settlementIds: number[] }>) {
    return this.changing(this.sendOnce('POST', '/api/Settleup/settle-person/undo', request));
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

  renameGroup(groupId: number, request: Idempotent<{ groupName: string }>): Observable<any> {
    return this.changing(this.sendOnce('PUT', `/api/Group/${groupId}/name`, request));
  }

  /** 409 with CURRENCY_LOCKED once the group has had an expense or a payment */
  changeCurrency(groupId: number, request: Idempotent<{ currency: string }>): Observable<any> {
    return this.changing(this.sendOnce('PUT', `/api/Group/${groupId}/currency`, request));
  }

  /** For 30 days after deleting it. `restored` is false when it was there already. */
  restoreGroup(groupId: number, request: Idempotent<object>): Observable<{ groupName: string; restored: boolean }> {
    return this.changing(this.sendOnce('POST', `/api/Group/${groupId}/restore`, request)).pipe(
      // Erased by now, or only someone else may: what is shown is out of date
      tap({ error: error => { if ([403, 404].includes(error?.status)) this.changedSubject.next(); } }));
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

  sendReminder(reminderData: ReminderRequest): Observable<any> {
    const url = `${this.BASE_URL}${this.ENDPOINTS.REMIND}`;
    return this.http.post<any>(url, reminderData);
  }

  onUpdateExpense(expense: Idempotent<object>) {
    return this.changing(this.sendOnce('PUT', this.ENDPOINTS.UPDATE_EXPENSE, expense));
  }

  onGetExpenseDetails(expenseId: number) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.GET_EXPENSE_DETAILS}/${expenseId}`;
    return this.http.get<any>(url);
  }

  /** 404 when the API hasn't kept it, or has it and it isn't deleted. */
  getDeletedExpense(expenseId: number) {
    return this.http.get<any>(`${this.BASE_URL}${this.ENDPOINTS.GET_EXPENSE_DETAILS}/${expenseId}/deleted`);
  }

  /** `restored` is false when it was there already. */
  restoreExpense(expenseId: number, request: Idempotent<object>): Observable<{ restored: boolean }> {
    return this.changing(this.sendOnce('POST', `${this.ENDPOINTS.GET_EXPENSE_DETAILS}/${expenseId}/restore`, request));
  }

  /** 20 events, newest first; `before` is the id of the last one shown. */
  getExpenseHistory(expenseId: number, before?: number) {
    const url = `${this.BASE_URL}${this.ENDPOINTS.GET_EXPENSE_DETAILS}/${expenseId}/history`;
    return this.http.get<{ events: ExpenseEvent[]; more: boolean }>(url, { params: before == null ? {} : { before } });
  }

  private capabilities$?: Observable<any>;

  /** What the API supports: nothing on an older API or on any error. An answer is kept, after an error the next call asks again. */
  private supports(name: string): Observable<boolean> {
    this.capabilities$ ??= this.http.get<any>(`${this.BASE_URL}${this.ENDPOINTS.GET_EXPENSE_DETAILS}/capabilities`).pipe(
      shareReplay(1)
    );
    return this.capabilities$.pipe(map(capabilities => capabilities?.[name] === true), catchError(() => of(false)));
  }

  /** Whether the API accepts several payers (#187). An older one would ignore `payments` and save a single payer. */
  supportsMultiplePayers(): Observable<boolean> {
    return this.supports('multiplePayers');
  }

  /** Whether the API stores the date and the note of an expense (#286). An older one would ignore them. */
  supportsDateAndNote(): Observable<boolean> {
    return this.supports('expenseDateAndNote');
  }
}
