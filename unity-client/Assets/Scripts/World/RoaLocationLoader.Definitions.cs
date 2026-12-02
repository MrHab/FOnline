using System;
using System.Collections;
using System.Collections.Generic;

namespace RealmOfAshes.World
{
    public sealed partial class RoaLocationLoader
    {
        private sealed class DefinitionFetch
        {
            public bool Done, Success;
            public string Error;
        }
        private readonly Dictionary<string, DefinitionFetch> _definitionFetches = new Dictionary<string, DefinitionFetch>(StringComparer.Ordinal);
        public int DefinitionRequestsStarted { get; private set; }

        /// <summary>Concurrent consumers share one request; explicit refreshes still fetch fresh data.</summary>
        public IEnumerator FetchDefinition(string locationId, Action<bool, string> onDone, bool useCache = false, bool forceRefresh = false)
        {
            if (string.IsNullOrEmpty(locationId)) { onDone?.Invoke(false, "Не указана локация."); yield break; }
            if (useCache && GetDefinition(locationId) != null) { onDone?.Invoke(true, null); yield break; }
            if (_definitionFetches.TryGetValue(locationId, out DefinitionFetch existing))
            {
                while (!existing.Done) yield return null;
                if (!forceRefresh) { onDone?.Invoke(existing.Success, existing.Error); yield break; }
            }
            var state = new DefinitionFetch(); _definitionFetches.Add(locationId, state);
            DefinitionRequestsStarted++;
            IEnumerator request = FetchDefinitionRequest(locationId, (ok, error) => { state.Success = ok; state.Error = error; });
            try { while (request.MoveNext()) yield return request.Current; }
            finally
            {
                (request as IDisposable)?.Dispose(); state.Done = true;
                if (_definitionFetches.TryGetValue(locationId, out var owner) && owner == state) _definitionFetches.Remove(locationId);
            }
            onDone?.Invoke(state.Success, state.Error);
        }
    }
}
