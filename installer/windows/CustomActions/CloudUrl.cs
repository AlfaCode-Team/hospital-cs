using System;
using System.Collections.Generic;

namespace NodeCustomActions
{
    /// <summary>
    /// Turns what a person typed into the cloud's address into the one the node stores.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ONE FILE, TWO BUILDS: this custom action (net472, C# 7.3) and
    /// Hospital.Node's setup screen (net10, nullable warnings as errors) both
    /// compile it, so the installer and the screen agree on every address.
    /// </para>
    /// <para>
    /// THE PORT IS OPTIONAL, AND SO IS THE SCHEME. On a hospital's own server
    /// network the cloud is usually reached as a bare name - redsea.hms.local,
    /// or redsea.hms.local:8411 on a development box - and nobody types
    /// "https://" in front of it. The node needs an absolute URL, so a bare name
    /// becomes two candidates, https first and then http, and the caller keeps
    /// the first one that answers. A port that is given is kept; one that is not
    /// is the scheme's own (443 or 80), and a default port that WAS typed is
    /// dropped, so the stored address is the same however it was written.
    /// </para>
    /// <para>
    /// "redsea.hms.local:8411" IS NOT A URL TO System.Uri - it reads the host as
    /// a scheme. That is why the scheme test is "contains ://" and not
    /// Uri.TryCreate.
    /// </para>
    /// <para>
    /// A PATH COPIED FROM THE BROWSER IS DROPPED when it is one of the console's
    /// own pages (/app, /auth/...). Staff copy the address bar, and the node
    /// appends /api/hms/... to whatever it is given.
    /// </para>
    /// </remarks>
    public static class CloudUrl
    {
        /// <summary>
        /// The absolute addresses to try, in order. Empty when the text is not an address at all.
        /// </summary>
        public static IList<string> Candidates(string typed)
        {
            var result = new List<string>();
            var raw = (typed ?? string.Empty).Trim().TrimEnd('/');

            if (raw.Length == 0 || raw.IndexOf(' ') >= 0)
            {
                return result;
            }

            if (raw.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                string root;

                if (TryRoot(raw, out root))
                {
                    result.Add(root);
                }

                return result;
            }

            foreach (var scheme in new[] { "https://", "http://" })
            {
                string root;

                if (TryRoot(scheme + raw, out root))
                {
                    result.Add(root);
                }
            }

            return result;
        }

        // NO NULLS AND out var: this file is also compiled into the test suite,
        // which builds with nullable warnings as errors, and into the custom
        // action, which is C# 7.3 and has no #nullable.
        private static bool TryRoot(string absolute, out string root)
        {
            root = string.Empty;

            if (!Uri.TryCreate(absolute, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                || string.IsNullOrEmpty(uri.Host))
            {
                return false;
            }

            // GetLeftPart(Authority) leaves the port out exactly when it is the
            // scheme's default, which is what makes the port optional.
            var authority = uri.GetLeftPart(UriPartial.Authority);
            var path = uri.AbsolutePath.TrimEnd('/');

            if (path.Length == 0
                || path.Equals("/app", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/app/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/auth", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/ping", StringComparison.OrdinalIgnoreCase))
            {
                root = authority;
                return true;
            }

            root = authority + path;
            return true;
        }
    }
}
