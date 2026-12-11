using System.Text;

namespace UniFiles;

internal enum ReductionStage : byte
{
    Input, Inspection, Lossless, High, Balanced, Compact, Visual, Consent, Publication
}

internal enum ReductionCause : byte
{
    Accepted, RetainedWithinMaximum, AboveMaximum, NotSmaller, BudgetExceeded, WithinTarget,
    Protected, Xfa, ActiveContent, InvalidStructure, UnverifiedHistory, MissingReference,
    StructuralRead, PageEvidence, TrailerEvidence, ObjectEvidence, StreamEvidence, NoImageChange,
    VisualRender, VisualPageLimit, VisualPageSize, VisualFieldUnsupported, VisualFieldMissing,
    VisualFieldFit, VisualAppearance, VisualPageCount, VisualGeometry, VisualImage,
    VisualCandidateRead, ConsentDeclined, WorkerUnavailable, TimeLimit, ResourceLimit, Destination,
    ChangedOriginal, Cancelled, InvalidInput, SignedVisualOnly, FormLosslessOnly, ColorLosslessOnly, Started,
    SignedConsentRequired, VisualEssentialContent, VisualUnsignedMark, VisualAttachmentsOmitted, VisualAnnotationsAtRisk, AdaptiveProfile
}

internal record ReductionAttempt(ReductionStage Stage, ReductionCause Cause, long? Bytes = null,
    int Edge = 0, int JpegQuality = 0, int Page = 0, int ErrorCode = 0)
{
    internal void Write(BinaryWriter writer)
    {
        writer.Write((byte)Stage);
        writer.Write((byte)Cause);
        writer.Write(Bytes ?? 0);
        writer.Write(Edge);
        writer.Write(JpegQuality);
        writer.Write(Page);
        writer.Write(ErrorCode);
    }

    internal static ReductionAttempt Read(BinaryReader reader)
    {
        var stage = (ReductionStage)reader.ReadByte();
        var cause = (ReductionCause)reader.ReadByte();
        long length = reader.ReadInt64();
        return new(stage, cause, length > 0 ? length : null, reader.ReadInt32(), reader.ReadInt32(),
            reader.ReadInt32(), reader.ReadInt32());
    }
}

internal enum ReductionPhase : byte { Inspecting, Structural, Sampling, Rendering, Validating, Saving, Consent }
internal record ReductionProgress(ReductionPhase Phase, int Done = 0, int Total = 0, int Edge = 0);

internal sealed class ReductionTrace(Action<ReductionAttempt>? send = null, Action<ReductionProgress>? progress = null)
{
    internal const byte FrameMarker = byte.MaxValue;
    internal const byte ProgressMarker = 254;
    internal void Progress(ReductionProgress value) => progress?.Invoke(value);
    private readonly List<ReductionAttempt> attempts = [];
    internal IReadOnlyList<ReductionAttempt> Items => attempts;

    internal void Add(ReductionAttempt attempt)
    {
        if (attempts.Count >= ReductionDiagnosis.MaximumAttempts) return;
        attempts.Add(attempt);
        send?.Invoke(attempt);
    }
}

internal static class ReductionDiagnosis
{
    internal const int MaximumAttempts = 40;

    internal static string LocalReport(Reduction result)
    {
        var report = new StringBuilder();
        report.AppendLine("Diagnóstico local UniFiles");
        report.AppendLine($"Classificação {result.Kind} | Original {result.Original:N0} bytes | Estado {result.Status}");
        if (result.TargetBytes.HasValue)
            report.AppendLine($"Alvo {result.TargetBytes:N0} bytes | Máximo {result.MaximumBytes:N0} bytes");
        if (result.Pages > 0) report.AppendLine($"Páginas {result.Pages} | Revisões ou seções xref {result.Sections}");
        if (result.SmallestVerified is long smallest)
            report.AppendLine($"Menor candidato verificado {smallest:N0} bytes");
        else
            report.AppendLine("Nenhum candidato completo foi validado.");
        if (result.Attempts.Where(a => a.Cause == ReductionCause.BudgetExceeded).Select(a => a.Bytes)
            .OfType<long>().DefaultIfEmpty().Min() is > 0 and var lowerBound)
            report.AppendLine($"Menor limite inferior entre gravações interrompidas {lowerBound:N0} bytes. O tamanho final dessas tentativas é desconhecido.");
        for (int i = 0; i < result.Attempts.Length; i++)
        {
            var attempt = result.Attempts[i];
            if (attempt.Cause == ReductionCause.Started && result.Attempts.Skip(i + 1)
                .Any(next => next.Stage == attempt.Stage && next.Edge == attempt.Edge && next.Cause != ReductionCause.Started)) continue;
            report.Append($"- {StageName(attempt.Stage)}");
            if (attempt.Edge != 0) report.Append($" ({attempt.Edge} px, JPEG {attempt.JpegQuality})");
            if (attempt.Page != 0) report.Append($", página {attempt.Page}");
            report.Append($" · {Reason(attempt.Cause)}");
            if (attempt.Bytes is long bytes) report.Append($" · {bytes:N0} bytes");
            if (attempt.ErrorCode != 0) report.Append($" · código 0x{attempt.ErrorCode:X8}");
            report.AppendLine();
        }
        return report.ToString();
    }

    private static string StageName(ReductionStage stage) => stage switch
    {
        ReductionStage.Input => "Entrada",
        ReductionStage.Inspection => "Inspeção de segurança",
        ReductionStage.Lossless => "Reescrita sem perdas",
        ReductionStage.High => "Recompressão de imagens em alta qualidade",
        ReductionStage.Balanced => "Recompressão equilibrada de imagens",
        ReductionStage.Compact => "Recompressão compacta de imagens",
        ReductionStage.Visual => "Reconstrução visual",
        ReductionStage.Consent => "Autorização",
        _ => "Publicação"
    };

    private static string Reason(ReductionCause cause) => cause switch
    {
        ReductionCause.Accepted => "Candidato aceito",
        ReductionCause.RetainedWithinMaximum => "Acima do alvo preferencial e dentro do máximo SED",
        ReductionCause.AboveMaximum => "Candidato verificado acima do máximo solicitado",
        ReductionCause.NotSmaller => "Candidato completo sem redução frente ao original",
        ReductionCause.BudgetExceeded => "Gravação interrompida pela cota de saída. Bytes indicam um limite inferior",
        ReductionCause.WithinTarget => "O original já se encontra dentro do limite aplicável",
        ReductionCause.Protected => "Criptografia ou permissões de proteção detectadas",
        ReductionCause.SignedConsentRequired => "Assinatura criptográfica detectada. As opções atuais não permitem uma cópia sem assinatura",
        ReductionCause.VisualEssentialContent => "Anexos ou anotações com conteúdo possivelmente essencial impedem a cópia visual",
        ReductionCause.VisualAttachmentsOmitted => "A cópia das páginas não inclui anexos incorporados; consulte o original",
        ReductionCause.VisualAnnotationsAtRisk => "Anotações detectadas; comentários e marcas não renderizadas podem ficar fora da cópia",
        ReductionCause.VisualUnsignedMark => "Metadado de identificação da cópia não assinada não pôde ser verificado",
        ReductionCause.AdaptiveProfile => "Perfil inicial escolhido por amostragem; o tamanho real será validado",
        ReductionCause.SignedVisualOnly => "Assinatura detectada. Somente é possível oferecer uma cópia visual sem assinatura",
        ReductionCause.Xfa => "Formulário XFA fora da cobertura do renderizador autorizado",
        ReductionCause.ActiveContent => "Ações ativas ou recursos externos detectados",
        ReductionCause.InvalidStructure => "Cabeçalho, referências ou objetos inválidos durante a inspeção de segurança",
        ReductionCause.UnverifiedHistory => "O histórico de revisões não pôde ser verificado",
        ReductionCause.MissingReference => "Um objeto referenciado pela estrutura a reescrever está ausente",
        ReductionCause.StructuralRead => "A leitura ou geração dos objetos da reescrita falhou",
        ReductionCause.PageEvidence => "Texto, contagem, caixas, orientação ou operações de página divergiram na cópia estrutural",
        ReductionCause.TrailerEvidence => "O trailer da cópia estrutural divergiu após a reabertura",
        ReductionCause.ObjectEvidence => "Objetos ou referências da cópia estrutural divergiram",
        ReductionCause.StreamEvidence => "O dicionário ou conteúdo de um fluxo da cópia estrutural divergiu",
        ReductionCause.NoImageChange => "Nenhuma imagem compatível ficou menor neste perfil",
        ReductionCause.FormLosslessOnly => "Campos interativos limitaram a tentativa estrutural à estratégia sem perdas",
        ReductionCause.ColorLosslessOnly => "O gerenciamento de cor limitou a tentativa estrutural à estratégia sem perdas",
        ReductionCause.VisualRender => "O renderizador local falhou ao abrir ou desenhar uma página",
        ReductionCause.VisualPageLimit => "O documento ultrapassa o limite de páginas da reconstrução",
        ReductionCause.VisualPageSize => "As dimensões visíveis estão fora da faixa suportada",
        ReductionCause.VisualFieldUnsupported => "Um campo preenchido usa um formato visual não verificável",
        ReductionCause.VisualFieldMissing => "Um campo preenchido não tem posição visível verificável",
        ReductionCause.VisualFieldFit => "Um valor preenchido não cabe no campo com tamanho legível",
        ReductionCause.VisualAppearance => "O candidato perdeu contraste ou detalhes visíveis além do limite",
        ReductionCause.VisualPageCount => "A contagem de páginas da cópia visual divergiu",
        ReductionCause.VisualGeometry => "Dimensões, orientação ou cobertura de página da cópia visual divergiram",
        ReductionCause.VisualImage => "Uma imagem da cópia visual está ausente ou ilegível",
        ReductionCause.VisualCandidateRead => "A cópia visual não pôde ser reaberta para validação",
        ReductionCause.ConsentDeclined => "Reconstrução visual não autorizada para este documento",
        ReductionCause.WorkerUnavailable => "Falha no processo isolado ou em sua comunicação",
        ReductionCause.TimeLimit => "Tempo limite do processo isolado atingido",
        ReductionCause.ResourceLimit => "Limite de memória, objetos, páginas ou entrada atingido",
        ReductionCause.Started => "Tentativa iniciada e interrompida antes de produzir um resultado",
        ReductionCause.Destination => "Falha na abertura, gravação ou publicação local do destino",
        ReductionCause.ChangedOriginal => "A verificação de integridade do original falhou",
        ReductionCause.Cancelled => "Operação cancelada",
        _ => "A entrada está vazia, ilegível ou fora de um caminho local permitido"
    };
}
