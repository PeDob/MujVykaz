window.oneDriveSync = {
    msalInstance: null,
    account: null,
    scopes: ["Files.ReadWrite"],

    init: async function (clientId) {
        if (!clientId || clientId.startsWith("TVOJE_")) return;

        const msalConfig = {
            auth: {
                clientId: clientId,
                authority: "https://login.microsoftonline.com/common",
                redirectUri: window.location.origin
            },
            cache: {
                cacheLocation: "localStorage",
                storeAuthStateInCookie: false
            }
        };

        this.msalInstance = new msal.PublicClientApplication(msalConfig);
        const accounts = this.msalInstance.getAllAccounts();
        if (accounts.length > 0) {
            this.account = accounts[0];
        }
    },

    isSignedIn: function () {
        return !!this.account;
    },

    signIn: async function () {
        if (!this.msalInstance) throw new Error("OneDrive není nakonfigurován (chybí Client ID).");

        const loginResponse = await this.msalInstance.loginPopup({
            scopes: this.scopes
        });
        this.account = loginResponse.account;
        return true;
    },

    signOut: async function () {
        if (this.msalInstance && this.account) {
            await this.msalInstance.logoutPopup({ account: this.account });
        }
        this.account = null;
    },

    _getToken: async function () {
        if (!this.msalInstance || !this.account) throw new Error("NOT_SIGNED_IN");

        try {
            const response = await this.msalInstance.acquireTokenSilent({
                scopes: this.scopes,
                account: this.account
            });
            return response.accessToken;
        } catch (e) {
            const response = await this.msalInstance.acquireTokenPopup({
                scopes: this.scopes
            });
            this.account = response.account;
            return response.accessToken;
        }
    },

    _ensureAppFolder: async function (token) {
        const checkRes = await fetch(
            "https://graph.microsoft.com/v1.0/me/drive/root/children?$filter=name eq 'MujVykaz' and folder ne null",
            { headers: { "Authorization": "Bearer " + token } }
        );
        const data = await checkRes.json();
        if (data.value && data.value.length > 0) return;

        await fetch("https://graph.microsoft.com/v1.0/me/drive/root/children", {
            method: "POST",
            headers: {
                "Authorization": "Bearer " + token,
                "Content-Type": "application/json"
            },
            body: JSON.stringify({
                name: "MujVykaz",
                folder: {},
                "@microsoft.graph.conflictBehavior": "fail"
            })
        });
    },

    readJsonFile: async function (fileName) {
        try {
            const token = await this._getToken();
            const res = await fetch(
                `https://graph.microsoft.com/v1.0/me/drive/root:/MujVykaz/${fileName}:/content`,
                { headers: { "Authorization": "Bearer " + token } }
            );
            if (res.status === 404) return null;
            if (!res.ok) return null;
            return await res.text();
        } catch (e) {
            console.warn("Chyba čtení z OneDrive:", e);
            return null;
        }
    },

    writeJsonFile: async function (fileName, jsonContent) {
        const token = await this._getToken();
        await this._ensureAppFolder(token);

        await fetch(
            `https://graph.microsoft.com/v1.0/me/drive/root:/MujVykaz/${fileName}:/content`,
            {
                method: "PUT",
                headers: {
                    "Authorization": "Bearer " + token,
                    "Content-Type": "application/json"
                },
                body: jsonContent
            }
        );
    }
};