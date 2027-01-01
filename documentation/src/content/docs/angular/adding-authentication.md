---
title: "Adding authentication to the client"
description: "Step-by-step integration of the backend's JWT + rotating refresh tokens into Angular — auth service with signals, a functional interceptor with single-flight refresh, route guards, login, email-link routes, and authenticated file loading."
sidebar:
  order: 6
---

The backend requires `Authorization: Bearer <token>` on every endpoint. This page is the
**integration guide** for sending it from the Angular client. It's the part of the
journey where backend security decisions (15-minute JWTs, rotating refresh tokens, reuse
detection) dictate client design.

:::note[Status]
This is now implemented in `ng-study-app` (`src/app/core/auth` and `src/app/features/auth`). The code below is
the original design. The real version also locks refreshes across tabs (step 7), keeps the session when the
server is merely unreachable, and adds register and account pages.
:::

## The contract you're integrating with

| Endpoint | Use |
|---|---|
| `POST /api/auth/login` → `AuthTokenDto` | Sign in |
| `POST /api/auth/register` → 201 `AuthTokenDto` / 202 | Sign up |
| `POST /api/auth/refresh { refreshToken }` → new `AuthTokenDto` | Get a new pair. **The old refresh token dies** |
| `POST /api/auth/logout { refreshToken }` → 204 | Revoke this device's family |
| `GET /api/auth/me` → `UserDto` | Who am I (roles for the admin UI) |

Two backend rules shape everything below:

1. **Access tokens live 15 minutes** with zero clock skew, so the client *will* see 401s and
   must refresh transparently.
2. **Refresh tokens rotate, and reuse revokes the family.** If two requests refresh with the
   **same** token concurrently, the loser looks like a replay and **both are logged out**.
   Refresh must be **single-flight**.

## Step 1 — Models

`src/app/core/auth/auth.models.ts`:

```ts
export interface UserDto {
  id: string;
  email: string;
  displayName: string | null;
  emailConfirmed: boolean;
  roles: string[];
}

export interface AuthTokenDto {
  accessToken: string;
  expiresAtUtc: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
  user: UserDto;
}
```

## Step 2 — `AuthService`: state as signals

`src/app/core/auth/auth.service.ts`:

```ts
import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, finalize, map, shareReplay, tap, throwError } from 'rxjs';
import { environment } from '../../../environments/environment';
import { ApiResponse } from '../models/api-responce.models';
import { AuthTokenDto, UserDto } from './auth.models';

const REFRESH_KEY = 'studyapp.refreshToken';

@Injectable({ providedIn: 'root' })
export class AuthService {
  // raw HttpClient on purpose: auth calls must not go through the interceptor's refresh logic
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly base = `${environment.apiUrl}/auth`;

  private readonly accessToken = signal<string | null>(null);   // memory only
  private readonly expiresAt = signal<number>(0);
  readonly user = signal<UserDto | null>(null);

  readonly isAuthenticated = computed(() => this.user() !== null);
  readonly isAdmin = computed(() => this.user()?.roles.includes('Admin') ?? false);

  private refreshInFlight$: Observable<string> | null = null;

  token(): string | null {
    // treat a token in its last 10 s as expired, so requests don't race the deadline
    return this.accessToken() && Date.now() < this.expiresAt() - 10_000 ? this.accessToken() : null;
  }

  login(email: string, password: string) {
    return this.http
      .post<ApiResponse<AuthTokenDto>>(`${this.base}/login`, { email, password })
      .pipe(map(r => r.data!), tap(tokens => this.store(tokens)));
  }

  /** Single-flight: concurrent callers share ONE refresh request (rotation + reuse detection demand it). */
  refresh(): Observable<string> {
    if (this.refreshInFlight$) return this.refreshInFlight$;

    const refreshToken = localStorage.getItem(REFRESH_KEY);
    if (!refreshToken) return throwError(() => new Error('Not signed in'));

    this.refreshInFlight$ = this.http
      .post<ApiResponse<AuthTokenDto>>(`${this.base}/refresh`, { refreshToken })
      .pipe(
        map(r => r.data!),
        tap({ next: tokens => this.store(tokens), error: () => this.clear() }),
        map(tokens => tokens.accessToken),
        finalize(() => (this.refreshInFlight$ = null)),
        shareReplay(1),
      );
    return this.refreshInFlight$;
  }

  /** Call once at startup: restores the session from the stored refresh token. */
  restore(): Promise<void> {
    if (!localStorage.getItem(REFRESH_KEY)) return Promise.resolve();
    return new Promise(resolve => this.refresh().subscribe({ next: () => resolve(), error: () => resolve() }));
  }

  logout() {
    const refreshToken = localStorage.getItem(REFRESH_KEY);
    this.clear();
    if (refreshToken) this.http.post(`${this.base}/logout`, { refreshToken }).subscribe({ error: () => {} });
    this.router.navigate(['/login']);
  }

  private store(tokens: AuthTokenDto) {
    this.accessToken.set(tokens.accessToken);
    this.expiresAt.set(Date.parse(tokens.expiresAtUtc));
    this.user.set(tokens.user);
    localStorage.setItem(REFRESH_KEY, tokens.refreshToken);   // the NEW token — the old one is now dead
  }

  private clear() {
    this.accessToken.set(null);
    this.user.set(null);
    localStorage.removeItem(REFRESH_KEY);
  }
}
```

Key decisions:

| Decision | Why |
|---|---|
| Access token **in memory** (a signal) | Not readable by scripts after a reload. Short-lived anyway |
| Refresh token in `localStorage` | The API returns it in the JSON body, so the client must keep it somewhere to survive reloads. Trade-off: readable by any XSS. (The markdown `html: false` + sanitiser mitigations matter here.) |
| **Always store the new refresh token** | Rotation: the old one is revoked the moment the server answers |
| `shareReplay(1)` + `finalize` | All concurrent callers subscribe to the same in-flight request. It's cleared when done |
| Raw `HttpClient` | Auth endpoints must bypass the retry-on-401 logic (a 401 from `/refresh` means "log in") |

:::tip[Hardening option: httpOnly cookie]
A stronger design returns the refresh token as an **`HttpOnly; Secure; SameSite=Strict` cookie** on
`/api/auth/refresh` and `/logout` only. JavaScript can't read it, so XSS can't steal it. That
requires a small backend change (`Response.Cookies.Append(...)` and reading the cookie in
`Refresh`) and `withCredentials: true` on those two calls, plus a CORS policy with
`AllowCredentials()`.
:::

## Step 3 — The interceptor

`src/app/core/auth/auth.interceptor.ts`:

```ts
import { HttpErrorResponse, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, switchMap, throwError } from 'rxjs';
import { environment } from '../../../environments/environment';
import { AuthService } from './auth.service';

const withToken = (req: HttpRequest<unknown>, token: string) =>
  req.clone({ setHeaders: { Authorization: `Bearer ${token}` } });

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);

  // only our API, and never the auth endpoints themselves
  if (!req.url.startsWith(environment.apiUrl) || req.url.includes('/auth/')) return next(req);

  const token = auth.token();
  // token missing or about to expire → refresh first (single-flight), then send
  const send$ = token
    ? next(withToken(req, token))
    : auth.refresh().pipe(switchMap(fresh => next(withToken(req, fresh))));

  return send$.pipe(
    catchError((error: unknown) => {
      // a 401 despite a token (e.g. API restarted with a new dev signing key) → refresh once and retry
      if (error instanceof HttpErrorResponse && error.status === 401 && token) {
        return auth.refresh().pipe(
          switchMap(fresh => next(withToken(req, fresh))),
          catchError(refreshError => {
            auth.logout();
            return throwError(() => refreshError);
          }),
        );
      }
      return throwError(() => error);
    }),
  );
};
```

```mermaid
sequenceDiagram
    participant A as Component A
    participant B as Component B
    participant I as authInterceptor
    participant S as AuthService
    participant API

    A->>I: GET /notes
    B->>I: GET /documents
    I->>S: token() → null (expired)
    I->>S: refresh()
    S->>API: POST /auth/refresh (R1)
    I->>S: refresh() → same in-flight observable
    API-->>S: new access + R2
    S-->>I: access (both callers)
    I->>API: GET /notes  Bearer …
    I->>API: GET /documents  Bearer …
```

Because `ApiService` is built on `HttpClient`, **every existing feature service gets authentication
without a single change**.

## Step 4 — Register the interceptor and restore the session

`src/app/app.config.ts`:

```ts
import { ApplicationConfig, inject, provideAppInitializer, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { routes } from './app.routes';
import { authInterceptor } from './core/auth/auth.interceptor';
import { AuthService } from './core/auth/auth.service';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    provideHttpClient(withInterceptors([authInterceptor])),
    // try to resume the session before the first route renders
    provideAppInitializer(() => inject(AuthService).restore()),
  ],
};
```

## Step 5 — Guards and routes

`src/app/core/auth/auth.guards.ts`:

```ts
import { CanActivateFn, Router } from '@angular/router';
import { inject } from '@angular/core';
import { AuthService } from './auth.service';

export const authGuard: CanActivateFn = (_route, state) => {
  const auth = inject(AuthService);
  return auth.isAuthenticated() || inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};

export const adminGuard: CanActivateFn = () =>
  inject(AuthService).isAdmin() || inject(Router).createUrlTree(['/']);
```

`src/app/app.routes.ts`:

```ts
export const routes: Routes = [
  { path: 'login', loadComponent: () => import('./features/auth/login.component').then(m => m.LoginComponent) },
  // the backend's email links point at these three routes (Auth:FrontendBaseUrl)
  { path: 'confirm-email', loadComponent: () => import('./features/auth/confirm-email.component').then(m => m.ConfirmEmailComponent) },
  { path: 'reset-password', loadComponent: () => import('./features/auth/reset-password.component').then(m => m.ResetPasswordComponent) },
  { path: 'forgot-password', loadComponent: () => import('./features/auth/forgot-password.component').then(m => m.ForgotPasswordComponent) },

  { path: '', canActivate: [authGuard],
    loadComponent: () => import('./layout/ui/app-shell.component').then(m => m.AppShellComponent) },
  { path: 'settings/ai', canActivate: [authGuard, adminGuard],
    loadComponent: () => import('./features/ai-settings/ui/ai-settings.component').then(m => m.AiSettingsComponent) },
];
```

Guards are **UX, not security**: the server enforces `[Authorize(Roles = Admin)]` regardless.
Hiding the AI-settings link for non-admins (`@if (auth.isAdmin())`) just avoids a 403 screen.

A minimal login component:

```ts
@Component({
  selector: 'app-login',
  imports: [FormsModule],
  template: `
    <form (ngSubmit)="submit()" class="mx-auto mt-24 max-w-sm space-y-3">
      <input name="email" type="email" [(ngModel)]="email" placeholder="Email" required />
      <input name="password" type="password" [(ngModel)]="password" placeholder="Password" required />
      @if (error()) { <p class="text-destructive text-sm">{{ error() }}</p> }
      <button type="submit" [disabled]="busy()">Sign in</button>
    </form>`,
})
export class LoginComponent {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  email = ''; password = '';
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);

  submit() {
    this.busy.set(true);
    this.auth.login(this.email, this.password).subscribe({
      next: () => this.router.navigateByUrl(this.route.snapshot.queryParamMap.get('returnUrl') ?? '/'),
      error: (e: HttpErrorResponse) => {
        // the envelope's message: "Invalid email or password." / "Confirm your email…" / "Too many attempts…"
        this.error.set(e.error?.message ?? 'Sign-in failed');
        this.busy.set(false);
      },
    });
  }
}
```

The confirm-email page reads `userId` and `token` from the query string and posts them to
`/api/auth/confirm-email`. Reset-password does the same with `email`, `token` and the new password.

## Step 6 — Files, images and PDFs

Anything the **browser** loads by URL (`<img src>`, `window.open`, a PDF viewer given a URL) skips
the interceptor, so there's no token and the request gets a 401. Load through `HttpClient` as a
`Blob` and hand the element an object URL:

```ts
// document.service.ts
private readonly http = inject(HttpClient);

/** Authenticated download → object URL. Revoke it when done to free memory. */
loadContentObjectUrl(id: string): Observable<string> {
  return this.http
    .get(this.getContentUrl(id), { responseType: 'blob' })   // interceptor adds the token
    .pipe(map(blob => URL.createObjectURL(blob)));
}
```

```ts
// document-viewer.component.ts
protected readonly objectUrl = signal<string | null>(null);

constructor() {
  effect(onCleanup => {
    const sub = this.documentService.loadContentObjectUrl(this.document().id)
      .subscribe(url => this.objectUrl.set(url));
    onCleanup(() => {
      sub.unsubscribe();
      const url = this.objectUrl();
      if (url) URL.revokeObjectURL(url);
    });
  });
}
// template: <img [src]="objectUrl()">  ·  <ngx-extended-pdf-viewer [src]="objectUrl()">
```

`<img [src]>` with a `blob:` URL may need `DomSanitizer.bypassSecurityTrustUrl` depending on
the Angular version. Alternatively, `ngx-extended-pdf-viewer` accepts
`[httpHeaders]="{ Authorization: 'Bearer ' + token }"`. For the citation click
(`window.open(getContentUrl(id))`), open the object URL instead.

## Step 7 — Multiple tabs

Each browser tab has its own `AuthService`, but they **share `localStorage`**. If two tabs refresh
with the same stored token at the same time, the backend sees reuse and revokes the family, and
both tabs are logged out. Options:

- Serialise refreshes across tabs with the **Web Locks API**:
  `navigator.locks.request('studyapp-refresh', () => firstValueFrom(this.refreshCore()))`, and
  re-read `localStorage` inside the lock (another tab may already have refreshed).
- Or broadcast new tokens with a `BroadcastChannel` so other tabs adopt them instead of refreshing.

This is a direct consequence of the server's strict rotation: **integration detail follows from
security design.**

## Checklist

- [ ] `provideHttpClient(withInterceptors([authInterceptor]))`
- [ ] Login, logout and a user menu showing `auth.user()?.displayName`
- [ ] `/confirm-email`, `/reset-password`, `/forgot-password` routes (email links)
- [ ] Guards on the shell and AI settings, admin link hidden for non-admins
- [ ] Blob loading for images, PDFs, downloads and citation clicks
- [ ] Cross-tab refresh coordination
- [ ] Handle 429 on login ("Too many attempts. Try again in a minute.")
