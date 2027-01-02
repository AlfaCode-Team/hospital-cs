using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace NodeCustomActions
{
    /// <summary>One branch the cloud offered.</summary>
    public sealed class BranchRow
    {
        public string Id;
        public string Code;
        public string Name;
        public bool IsActive = true;
    }

    /// <summary>What asking the cloud for its branches came to.</summary>
    public sealed class BranchLookupResult
    {
        /// <summary>True only with a non-empty list.</summary>
        public bool Ok;

        /// <summary>The address that answered, in the form to store.</summary>
        public string Root;

        /// <summary>A sentence for the person at the installer.</summary>
        public string Message = string.Empty;

        public List<BranchRow> Branches = new List<BranchRow>();
    }

    /// <summary>
    /// Signs in to a hospital's cloud as an administrator and lists its branches:
    /// the installer's copy of the node's own setup screen (SetupService.BranchesAsync).
    /// </summary>
    /// <remarks>
    /// <para>
    /// NO Session HERE, so it can be exercised from a console program against a
    /// real cloud without building an MSI. BranchLookup is the thin layer that
    /// moves the answer into MSI properties and the list box.
    /// </para>
    /// <para>
    /// .NET FRAMEWORK 4.7.2, NOT THE NODE'S .NET 10: no System.Text.Json and no
    /// HttpClient worth the reference. HttpWebRequest and JavaScriptSerializer
    /// both ship with every Windows this installer supports.
    /// </para>
    /// <para>
    /// THE CREDENTIALS BUY ONE TOKEN, which lists the branches and is then
    /// signed out. Nothing is written anywhere, the same rule the setup screen
    /// keeps: a branch machine never holds a person's password.
    /// </para>
    /// </remarks>
    public static class BranchDirectory
    {
        private const int TimeoutMs = 15000;

        public static BranchLookupResult Find(string address, string username, string password)
        {
            EnableModernTls();

            var candidates = CloudUrl.Candidates(address);

            if ((address ?? string.Empty).Trim().Length == 0)
            {
                return Fail("Type your hospital's cloud address first.");
            }

            if (candidates.Count == 0)
            {
                return Fail("That is not a web address. Type the address the hospital's staff open in a "
                    + "browser, for example redsea.hkm-hsm.com - with or without https:// and a port.");
            }

            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                return Fail("Type the username and password of a hospital administrator. "
                    + "They are used once, to read the list of branches, and are not saved.");
            }

            var body = new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            {
                { "username", username.Trim() },
                { "password", password },
            });

            // TRY EACH CANDIDATE UNTIL ONE ANSWERS. "Answers" is any HTTP status at
            // all - a 401 from https is the right server, and trying http after it
            // would only send the password in the clear for nothing.
            Reply signIn = null;
            string root = null;
            var unreachable = new List<string>();

            foreach (var candidate in candidates)
            {
                try
                {
                    signIn = Send("POST", candidate + "/api/hms/auth/login", body, null);
                    root = candidate;
                    break;
                }
                catch (WebException exception)
                {
                    unreachable.Add(candidate + " (" + Plain(exception) + ")");
                }
            }

            if (signIn == null)
            {
                return Fail("That address could not be reached: " + string.Join("; ", unreachable.ToArray())
                    + ". Check this PC is on the hospital's network and the name is spelled right.");
            }

            if (signIn.Status >= 300 && signIn.Status < 400)
            {
                return Fail(root, ("The cloud at " + root + " sends this address on to "
                    + (signIn.Location ?? "another address") + ". Type that address instead."));
            }

            if (signIn.Status < 200 || signIn.Status >= 300)
            {
                var platform = PlatformMessage(root);

                if (platform != null)
                {
                    return Fail(root, (platform));
                }

                if (signIn.Status == 401 || signIn.Status == 422)
                {
                    return Fail(root, ("The cloud did not accept that username and password."));
                }

                if (signIn.Status == 404)
                {
                    return Fail(root, ("A server answered at " + root + ", but it does not serve a "
                        + "hospital at that name. Use the exact address the hospital's own staff open in a "
                        + "browser - an IP address, or another name for the same machine, will not do."));
                }

                return Fail(root, ("The cloud answered the sign-in with " + signIn.Status + ". "
                    + CloudMessage(signIn.Body)));
            }

            var token = Field(Parse(signIn.Body), "token") as string;

            if (string.IsNullOrEmpty(token))
            {
                return Fail(root, ("The cloud accepted the sign-in but sent no session token. "
                    + "Check the address points at the hospital system itself."));
            }

            try
            {
                Reply list;

                try
                {
                    list = Send("GET", root + "/api/hms/admin/branches", null, token);
                }
                catch (WebException exception)
                {
                    return Fail(root, ("The cloud stopped answering while sending the list: " + Plain(exception)));
                }

                if (list.Status < 200 || list.Status >= 300)
                {
                    if (CloudCode(list.Body) == "hms.password_change_required")
                    {
                        return Fail(root, ("This account has to change its password first. Sign in once "
                            + "in a browser at " + root + "/app, change it there, and try again."));
                    }

                    return Fail(root, (list.Status == 401 || list.Status == 403
                        ? "That account signed in, but may not read the list of branches. "
                            + "Use a hospital administrator's or the owner's account. " + CloudMessage(list.Body)
                        : "The cloud answered the branch list with " + list.Status + ". " + CloudMessage(list.Body)));
                }

                var branches = Rows(Parse(list.Body));

                if (branches.Count == 0)
                {
                    return Fail(root, ("The cloud has no branches this account may see. "
                        + "Create one in Administration, then Branches."));
                }

                return new BranchLookupResult { Ok = true, Root = root, Branches = branches };
            }
            catch (ArgumentException)
            {
                // JavaScriptSerializer's way of saying "not JSON".
                return Fail(root, ("The cloud's answer was not what this installer expected. "
                    + "Check the address points at the hospital system itself."));
            }
            finally
            {
                SignOut(root, token);
            }
        }

        /// <summary>
        /// For an address typed on the branch page without http:// or https://:
        /// the first candidate whose /ping answers, or https when none does.
        /// </summary>
        public static string Complete(string address)
        {
            var candidates = CloudUrl.Candidates(address);

            if (candidates.Count == 0)
            {
                return (address ?? string.Empty).Trim();
            }

            if (candidates.Count == 1)
            {
                return candidates[0];
            }

            EnableModernTls();

            foreach (var candidate in candidates)
            {
                try
                {
                    Send("GET", candidate + "/ping", null, null, 5000);
                    return candidate;
                }
                catch (WebException)
                {
                    // the next scheme
                }
            }

            return candidates[0];
        }

        // ── the wire ────────────────────────────────────────────────────────

        private sealed class Reply
        {
            public int Status;
            public string Body = string.Empty;
            public string Location;
        }

        /// <summary>
        /// Throws WebException only when no HTTP answer came back at all; any
        /// status, 500 included, is returned.
        /// </summary>
        private static Reply Send(string method, string url, string json, string token, int timeoutMs = TimeoutMs)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            request.Accept = "application/json";
            request.UserAgent = "HKM-Hospital-Node-Installer";

            // A REDIRECT IS REPORTED, NOT FOLLOWED. Followed, a 301 from http to
            // https turns the sign-in POST into a GET and the cloud answers with
            // a login page, which reads as "wrong password".
            request.AllowAutoRedirect = false;

            if (token != null)
            {
                request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            }

            if (json != null)
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                request.ContentType = "application/json";
                request.ContentLength = bytes.Length;

                using (var stream = request.GetRequestStream())
                {
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            else if (method == "POST")
            {
                request.ContentLength = 0;
            }

            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    return Read(response);
                }
            }
            catch (WebException exception) when (exception.Response is HttpWebResponse)
            {
                using (var response = (HttpWebResponse)exception.Response)
                {
                    return Read(response);
                }
            }
        }

        private static Reply Read(HttpWebResponse response)
        {
            var reply = new Reply { Status = (int)response.StatusCode, Location = response.Headers["Location"] };

            using (var stream = response.GetResponseStream())
            {
                if (stream != null)
                {
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        reply.Body = reader.ReadToEnd();
                    }
                }
            }

            return reply;
        }

        private static void SignOut(string root, string token)
        {
            try
            {
                Send("POST", root + "/api/hms/auth/logout", null, token, 5000);
            }
            catch (WebException)
            {
                // The token expires on its own; a failed sign-out is not worth a message.
            }
        }

        /// <summary>
        /// .NET 4.7.2 ON AN UNPATCHED WINDOWS OFFERS TLS 1.0 ONLY, and a cloud
        /// behind a current web server refuses that - which shows up as "could
        /// not create SSL/TLS secure channel" against an address that opens fine
        /// in a browser. 1.2 is added, never taken away.
        /// </summary>
        private static void EnableModernTls()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch (NotSupportedException)
            {
                // Nothing older than 1.2 to fall back to that would help.
            }
        }

        // ── the answers ─────────────────────────────────────────────────────

        /// <summary>
        /// The platform's own host answers /ping with "tenant": null. Signing in
        /// there always fails, and the person needs to be told why in words.
        /// </summary>
        private static string PlatformMessage(string root)
        {
            try
            {
                var ping = Send("GET", root + "/ping", null, null, 8000);

                if (ping.Status < 200 || ping.Status >= 300)
                {
                    return null;
                }

                var document = Parse(ping.Body) as IDictionary<string, object>;

                if (document != null && document.ContainsKey("tenant") && document["tenant"] == null)
                {
                    return new Uri(root).Host + " is the hospital platform's own address, not a hospital's, "
                        + "so there are no users behind it. Type your hospital's own address - the one its "
                        + "staff open in a browser, such as redsea.hkm-hsm.com.";
                }
            }
            catch (Exception exception) when (exception is WebException || exception is ArgumentException)
            {
            }

            return null;
        }

        private static List<BranchRow> Rows(object document)
        {
            // THE CLOUD PAGINATES SOME LISTS AND NOT OTHERS: the rows arrive as
            // the array itself or under "data". Same rule as the setup screen.
            var rows = Field(document, "data") as IList ?? document as IList;
            var result = new List<BranchRow>();

            if (rows == null)
            {
                return result;
            }

            foreach (var item in rows)
            {
                var row = item as IDictionary<string, object>;

                if (row == null)
                {
                    continue;
                }

                Guid id;

                if (!Guid.TryParse(Field(row, "id") as string, out id))
                {
                    continue;
                }

                var active = Field(row, "isActive") ?? Field(row, "is_active");

                result.Add(new BranchRow
                {
                    Id = id.ToString("D"),
                    Code = (Field(row, "code") as string ?? string.Empty).Trim(),
                    Name = (Field(row, "name") as string ?? string.Empty).Trim(),
                    IsActive = !(Equals(active, false) || Equals(active, 0) || Equals(active, "0")),
                });
            }

            return result;
        }

        private static object Parse(string body) =>
            new JavaScriptSerializer().DeserializeObject(string.IsNullOrWhiteSpace(body) ? "{}" : body);

        private static object Field(object document, string name)
        {
            var map = document as IDictionary<string, object>;
            object value;

            return map != null && map.TryGetValue(name, out value) ? value : null;
        }

        /// <summary>The cloud's own error sentence, when it sent one: {"error":{"message":…}}.</summary>
        private static string CloudMessage(string body)
        {
            try
            {
                var message = Field(Field(Parse(body), "error"), "message") as string;
                return string.IsNullOrWhiteSpace(message) ? string.Empty : "The cloud said: " + message.Trim();
            }
            catch (ArgumentException)
            {
                return string.Empty;
            }
        }

        private static string CloudCode(string body)
        {
            try
            {
                return Field(Field(Parse(body), "error"), "code") as string;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static string Plain(WebException exception)
        {
            switch (exception.Status)
            {
                case WebExceptionStatus.NameResolutionFailure:
                    return "the name is not known on this network";
                case WebExceptionStatus.ConnectFailure:
                    return "nothing is listening there";
                case WebExceptionStatus.Timeout:
                    return "no answer within 15 seconds";
                case WebExceptionStatus.TrustFailure:
                    return "its certificate is not trusted by this PC";
                case WebExceptionStatus.SecureChannelFailure:
                    return "it does not speak https";
                default:
                    return exception.Message;
            }
        }

        private static BranchLookupResult Fail(string message) => new BranchLookupResult { Message = message };

        private static BranchLookupResult Fail(string root, string message) =>
            new BranchLookupResult { Root = root, Message = message };
    }
}
