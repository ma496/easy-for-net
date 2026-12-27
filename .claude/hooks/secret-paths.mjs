/**
 * Which files hold live credentials — one list, read by every guard that needs it.
 *
 * The write guard and the read guard used to disagree with each other and with the shell
 * guard: writes protected `.env` and `.env.local` only, so `.env.production` could be
 * overwritten, and nothing at all stopped the Read tool opening a per-environment settings
 * file that the shell guard refuses to `cat`. A secret is a secret whichever tool reaches it.
 *
 * A path is judged by the file it opens, not by how it is spelled: `canonical` undoes the
 * spellings Windows accepts for the same file before a rule sees it.
 */
import { posix } from "node:path";

/** Every dotenv file — `.env`, `.env.local`, `.env.production`, … — except shared templates. */
const DOTENV = /(^|\/)\.env(\.[\w-]+)*$/i;
const TEMPLATE = /\.example$/i;

/**
 * The 8.3 short names Windows gives these files: `ENV~1`, `ENV~1.LOC`, `ENVPRO~1.LOC` (for
 * `.env.production.local`), `APPSET~1.JSO`, and past four alike a hashed one, `AP12AB~1.JSO`. One does
 * not say which file it stands for, so all are refused but a template's `.EXA`. The shell guard
 * reads it too.
 */
export const SHORT_NAME = /(?:env\w{0,3}|appset|(?:en|ap)[\da-f]{4})~\d+(?!\.exa(?![\w-]))(?:\.\w{1,3})?(?![\w-])/i;
const SHORT_NAME_PATH = new RegExp(`(^|/)${SHORT_NAME.source}$`, "i");

export const SECRETS = [
  {
    test: (p) => DOTENV.test(p) && !TEMPLATE.test(p),
    what: "holds live secrets",
    instead: "Use .env.example, and ask the user for any value you need from the real file.",
  },
  {
    test: (p) => /(^|\/)appsettings\.(Development|Testing|Production|Staging)\.json$/i.test(p),
    what: "is a per-machine settings file holding live credentials, and it is not in source control",
    instead: "Use appsettings.json, which carries safe defaults, and ask the user for any real value.",
  },
  {
    test: (p) => SHORT_NAME_PATH.test(p),
    what: "is a Windows short name that may stand for a file holding live secrets",
    instead: "Name the file in full.",
  },
];

/**
 * A path with Windows' other spellings of the same file undone: backslashes, `.` and `..` parts, a
 * drive with no slash after it (`C:.env`), a stream (`.env::$DATA`), and the trailing dots and
 * spaces Windows drops. The rules ignore case, as Windows and macOS do. Applied on every platform:
 * on Linux it only refuses a few names nobody uses.
 */
function canonical(rawPath) {
  const path = posix.normalize(rawPath.replace(/\\/g, "/")).replace(/\/+$/, "");
  const cut = path.lastIndexOf("/") + 1;
  const name = path
    .slice(cut)
    .replace(/^[a-z]:/i, "")
    .replace(/:.*$/s, "")
    .replace(/(?<![. ])[. ]+$/, "");
  return path.slice(0, cut) + name;
}

/** The secret rule a path falls under, or null. */
export function secretRuleFor(rawPath) {
  if (!rawPath) return null;
  const path = canonical(String(rawPath));
  return SECRETS.find((rule) => rule.test(path)) ?? null;
}
