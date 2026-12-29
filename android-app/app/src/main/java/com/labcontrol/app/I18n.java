package com.labcontrol.app;

import android.content.Context;
import android.content.SharedPreferences;

// App language: Bengali (default, as before) or English, chosen in the
// menu and kept in the same preferences file as everything else.
// Every visible string goes through t(bengali, english) so the whole
// UI, dialogs, toasts and notifications follow the chosen language.
final class I18n {
    private I18n() {}

    static boolean isEnglish(Context ctx) {
        if (ctx == null) return false;
        SharedPreferences prefs =
                ctx.getSharedPreferences("labcontrol", Context.MODE_PRIVATE);
        return "en".equals(prefs.getString("language", "bn"));
    }

    static String t(Context ctx, String bengali, String english) {
        return isEnglish(ctx) ? english : bengali;
    }
}
