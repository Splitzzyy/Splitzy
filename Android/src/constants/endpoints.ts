import Constants from "expo-constants";

// Server URLs come from app.json "extra" (overridable at build time, see app.config.js).
function configuredUrl(key: "apiBaseUrl" | "webBaseUrl"): string {
  const value = Constants.expoConfig?.extra?.[key];
  if (typeof value !== "string" || value.length === 0) {
    throw new Error(`Missing expo.extra.${key} in app.json`);
  }
  return value.replace(/\/+$/, "");
}

/** Backend API origin, e.g. https://splitzy.example.com */
export const API_BASE_URL = configuredUrl("apiBaseUrl");
/** Public website origin, used for links such as the privacy policy. */
export const WEB_BASE_URL = configuredUrl("webBaseUrl");

export const ENDPOINTS = {
  // Auth
  LOGIN: "/api/Auth/login",
  REGISTER: "/api/Auth/signup",
  GOOGLE_LOGIN: "/api/Auth/google-login",
  LOGOUT: "/api/Auth/logout",
  REFRESH: "/api/Auth/refresh",
  FORGOT_PASSWORD: "/api/Auth/forget-password",
  RESET_PASSWORD: "/api/Auth/verify",
  VERIFY_EMAIL: "/api/Auth/verify-email",
  RESEND_VERIFICATION: "/api/Auth/resend-verification",

  // Dashboard
  DASHBOARD: "/api/Dashboard/dashboard",
  RECENT_ACTIVITY: "/api/Dashboard/recent",
  SEND_REMINDER: "/api/Dashboard/reminder",

  // Groups
  CREATE_GROUP: "/api/Group/CreateGroup",
  ALL_GROUPS: "/api/Group/GetAllGroupByUser",
  GROUP_OVERVIEW: "/api/Group/GetGroupOverview",
  ADD_USERS_TO_GROUP: "/api/Group/AddUsersToGroup",
  DELETE_GROUP: "/api/Group/DeleteGroup",

  // Expenses
  ADD_EXPENSE: "/api/Expense/AddExpense",
  UPDATE_EXPENSE: "/api/Expense/UpdateExpense",
  DELETE_EXPENSE: "/api/Expense/DeleteExpense",
  GET_EXPENSE: "/api/Expense",

  // Settle Up
  SETTLE_UP: "/api/Settleup/settle-up",

  // Users
  ALL_USERS: "/api/User/GetAllUsers",
  USER_SUMMARY: "/api/User/summary",
} as const;
