using Microsoft.EntityFrameworkCore;

namespace ControlCenter.Api.Dados;

public sealed class RegistroComando
{
    public long Id { get; set; }
    public DateTime QuandoUtc { get; set; }
    public required string Usuario { get; set; }
    public required string Acao { get; set; }
    public required string Alvo { get; set; }
    public string? Dados { get; set; }
    public int Status { get; set; }
    public bool Sucesso { get; set; }
    public string? Erro { get; set; }
    public long DuracaoMs { get; set; }
}

public sealed class RegistroIdempotencia
{
    public required string Chave { get; set; }
    public required string Usuario { get; set; }
    public required string Metodo { get; set; }
    public required string Caminho { get; set; }
    public int Status { get; set; }
    public required string CorpoJson { get; set; }
    public DateTime CriadoUtc { get; set; }
}

public sealed class HistoricoDb(DbContextOptions<HistoricoDb> options) : DbContext(options)
{
    public DbSet<RegistroComando> Comandos => Set<RegistroComando>();
    public DbSet<RegistroIdempotencia> Idempotencias => Set<RegistroIdempotencia>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var e = model.Entity<RegistroComando>();
        e.ToTable("Comandos");
        e.Property(x => x.Usuario).HasMaxLength(100);
        e.Property(x => x.Acao).HasMaxLength(100);
        e.Property(x => x.Alvo).HasMaxLength(300);
        e.Property(x => x.Dados).HasMaxLength(2000);
        e.Property(x => x.Erro).HasMaxLength(500);
        // o SQLite devolve a data sem fuso: sem isto ela sairia no JSON sem o "Z" e o cliente a leria como hora local
        e.Property(x => x.QuandoUtc).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        e.HasIndex(x => x.QuandoUtc);
        e.HasIndex(x => x.Acao);

        var id = model.Entity<RegistroIdempotencia>();
        id.ToTable("Idempotencias");
        id.HasKey(x => new { x.Chave, x.Usuario, x.Metodo, x.Caminho });
        id.Property(x => x.Chave).HasMaxLength(128);
        id.Property(x => x.Usuario).HasMaxLength(100);
        id.Property(x => x.Metodo).HasMaxLength(16);
        id.Property(x => x.Caminho).HasMaxLength(300);
        id.Property(x => x.CorpoJson).HasMaxLength(16000);
        id.Property(x => x.CriadoUtc).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        id.HasIndex(x => x.CriadoUtc);
    }
}
