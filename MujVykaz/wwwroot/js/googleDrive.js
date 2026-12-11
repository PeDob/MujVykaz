/*
 * Google Drive bridge pro GoogleDriveProvider.
 * Používá Google Identity Services (GIS) + Drive REST API. Data ukládá do složky
 * "MujVykaz" v Drive uživatele (scope drive.file => aplikace vidí jen své soubory).
 */
(function () {
    "use strict";

    const SCOPE = "https://www.googleapis.com/auth/drive.file";
    const FOLDER_NAME = "MujVykaz";
    const TOKEN_KEY = "mujvykaz_gdrive_token";

    let accessToken = null;
    let tokenClient = null;
    let clientId = null;
    let folderId = null;

    // GIS skript je v index.html načten s async defer, proto počkáme na jeho API.
    function waitForGoogleIdentity() {
        return new Promise((resolve, reject) => {
            const started = Date.now();
            const check = () => {
                if (window.google && window.google.accounts && window.google.accounts.oauth2) {
                    resolve(window.google.accounts.oauth2);
                    return;
                }
                if (Date.now() - started > 10000) {
                    reject(new Error("Google Identity Services se nenačetl."));
                    return;
                }
                setTimeout(check, 100);
            };
            check();
        });
    }

    function saveToken(token, expiresIn) {
        accessToken = token;
        try {
            sessionStorage.setItem(TOKEN_KEY, JSON.stringify({
                token: token,
                expiresAt: Date.now() + (expiresIn || 3600) * 1000
            }));
        } catch (e) {
            // sessionStorage může být blokovaný - token zůstane alespoň v paměti.
        }
    }

    function restoreToken() {
        try {
            const raw = sessionStorage.getItem(TOKEN_KEY);
            if (!raw) return;
            const saved = JSON.parse(raw);
            if (saved.token && saved.expiresAt > Date.now()) accessToken = saved.token;
        } catch (e) {
            // Ignorujeme poškozený záznam.
        }
    }

    function clearToken() {
        accessToken = null;
        try { sessionStorage.removeItem(TOKEN_KEY); } catch (e) { /* ignored */ }
    }

    async function apiFetch(url, options) {
        const response = await fetch(url, {
            ...options,
            headers: {
                ...(options && options.headers ? options.headers : {}),
                "Authorization": "Bearer " + accessToken
            }
        });
        if (!response.ok && response.status !== 404) {
            let detail = "";
            try { detail = (await response.json()).error?.message || ""; } catch (e) { /* ignored */ }
            throw new Error("Google Drive API: " + response.status + " " + detail);
        }
        return response;
    }

    async function ensureFolder() {
        if (folderId) return folderId;

        const query = encodeURIComponent(
            "name = '" + FOLDER_NAME + "' and mimeType = 'application/vnd.google-apps.folder' and trashed = false"
        );
        const search = await apiFetch(
            "https://www.googleapis.com/drive/v3/files?q=" + query + "&fields=files(id)&spaces=drive",
            { method: "GET" }
        );
        const found = search.ok ? await search.json() : { files: [] };
        if (found.files && found.files.length > 0) {
            folderId = found.files[0].id;
            return folderId;
        }

        const created = await apiFetch("https://www.googleapis.com/drive/v3/files", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({
                name: FOLDER_NAME,
                mimeType: "application/vnd.google-apps.folder"
            })
        });
        const folder = await created.json();
        folderId = folder.id;
        return folderId;
    }

    async function findFile(fileName) {
        const parent = await ensureFolder();
        const query = encodeURIComponent(
            "name = '" + fileName + "' and '" + parent + "' in parents and trashed = false"
        );
        const response = await apiFetch(
            "https://www.googleapis.com/drive/v3/files?q=" + query + "&fields=files(id)&spaces=drive",
            { method: "GET" }
        );
        if (!response.ok) return null;
        const data = await response.json();
        return data.files && data.files.length > 0 ? data.files[0].id : null;
    }

    window.googleDriveSync = {
        init: async function (id) {
            if (!id || id.startsWith("TVOJE_")) return;
            clientId = id;
            const gis = await waitForGoogleIdentity();
            tokenClient = gis.initTokenClient({
                client_id: clientId,
                scope: SCOPE,
                callback: function (response) {
                    if (response && response.access_token) {
                        saveToken(response.access_token, response.expires_in);
                    }
                },
                error_callback: function (error) {
                    console.warn("Google přihlášení: ", error);
                }
            });
            restoreToken();
        },

        isSignedIn: function () {
            return !!accessToken;
        },

        signIn: function () {
            return new Promise((resolve) => {
                if (!tokenClient) {
                    resolve(false);
                    return;
                }
                tokenClient.callback = function (response) {
                    if (response && response.access_token) {
                        saveToken(response.access_token, response.expires_in);
                        resolve(true);
                    } else {
                        resolve(false);
                    }
                };
                tokenClient.error_callback = function (error) {
                    console.warn("Google přihlášení: ", error);
                    resolve(false);
                };
                tokenClient.requestAccessToken({ prompt: "select_account" });
            });
        },

        signOut: function () {
            const token = accessToken;
            clearToken();
            folderId = null;
            if (token && window.google && window.google.accounts && window.google.accounts.oauth2) {
                window.google.accounts.oauth2.revoke(token, function () { /* ignored */ });
            }
        },

        readJsonFile: async function (fileName) {
            if (!accessToken) return null;
            const id = await findFile(fileName);
            if (!id) return null;
            const response = await apiFetch(
                "https://www.googleapis.com/drive/v3/files/" + encodeURIComponent(id) + "?alt=media",
                { method: "GET" }
            );
            if (!response.ok) return null;
            return await response.text();
        },

        writeJsonFile: async function (fileName, jsonContent) {
            if (!accessToken) throw new Error("Google Drive není připojen.");
            const id = await findFile(fileName);
            const blob = new Blob([jsonContent], { type: "application/json" });

            if (id) {
                await apiFetch(
                    "https://www.googleapis.com/upload/drive/v3/files/" + encodeURIComponent(id) + "?uploadType=media",
                    { method: "PATCH", body: blob }
                );
                return;
            }

            const parent = await ensureFolder();
            const boundary = "mujvykaz_boundary";
            const metadata = JSON.stringify({ name: fileName, parents: [parent] });
            const body = new Blob([
                "--" + boundary + "\r\n" +
                "Content-Type: application/json; charset=UTF-8\r\n\r\n" + metadata + "\r\n" +
                "--" + boundary + "\r\n" +
                "Content-Type: application/json\r\n\r\n" + jsonContent + "\r\n" +
                "--" + boundary + "--"
            ], { type: "multipart/related; boundary=" + boundary });

            await apiFetch("https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart", {
                method: "POST",
                body: body
            });
        }
    };
})();
