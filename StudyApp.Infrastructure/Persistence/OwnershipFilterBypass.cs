using StudyApp.Application.Common;

namespace StudyApp.Infrastructure.Persistence;

// Scoped, so it suspends the filter on this request's AppDbContext only.
public sealed class OwnershipFilterBypass : IOwnershipFilterBypass
{
    private readonly AppDbContext _context;

    public OwnershipFilterBypass(AppDbContext context) => _context = context;

    public IDisposable Suspend()
    {
        _context.OwnershipFilterSuspensions++;
        return new Resume(_context);
    }

    private sealed class Resume : IDisposable
    {
        private AppDbContext? _context;
        public Resume(AppDbContext context) => _context = context;

        public void Dispose()
        {
            if (_context is null) return; // double-dispose must not re-enable early
            _context.OwnershipFilterSuspensions--;
            _context = null;
        }
    }
}
