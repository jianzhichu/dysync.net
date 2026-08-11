namespace dy.net.storage
{
    internal sealed class HttpResponseOwner : IAsyncDisposable
    {
        private readonly HttpResponseMessage _response;

        public HttpResponseOwner(HttpResponseMessage response) => _response = response;

        public ValueTask DisposeAsync()
        {
            _response.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
