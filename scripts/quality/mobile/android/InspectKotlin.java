import com.google.gson.Gson;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;
import java.util.regex.Pattern;
import org.jetbrains.kotlin.cli.FrontendConfigurationKeysKt;
import org.jetbrains.kotlin.cli.jvm.compiler.EnvironmentConfigFiles;
import org.jetbrains.kotlin.cli.jvm.compiler.KotlinCoreEnvironment;
import org.jetbrains.kotlin.com.intellij.openapi.editor.Document;
import org.jetbrains.kotlin.com.intellij.openapi.util.Disposer;
import org.jetbrains.kotlin.com.intellij.psi.PsiElement;
import org.jetbrains.kotlin.com.intellij.psi.PsiErrorElement;
import org.jetbrains.kotlin.com.intellij.psi.util.PsiTreeUtil;
import org.jetbrains.kotlin.config.CompilerConfiguration;
import org.jetbrains.kotlin.compiler.plugin.CompilerPluginRegistrar;
import org.jetbrains.kotlin.psi.*;

class InspectKotlin {
    private static final Set<String> LABELS = Set.of("Text", "BasicText", "TextField", "OutlinedTextField", "Label");
    private static final Set<String> TEXT_ARGUMENTS = Set.of("text", "contentDescription", "label", "placeholder", "error");
    private static final Set<String> IO = Set.of(
        "OkHttpClient", "Retrofit", "Room", "SQLiteDatabase", "HttpURLConnection", "DriverManager", "openConnection"
    );
    private static final Pattern FEATURE = Pattern.compile("(?:^|\\.)features?\\.(\\w+)");
    private static final Pattern VIEW_IO = Pattern.compile(
        "^(okhttp3\\.|retrofit2\\.|androidx\\.(room|sqlite)\\.|android\\.database\\.|java\\.(sql|net)\\.)"
    );
    private static final Pattern LOGGING = Pattern.compile(
        "(?:^|\\.)(?:(?:Log|Timber)\\.(?:[vdiwe]|wtf|println)|(?:logger|Logger)\\.(?:debug|info|warn|error|trace)"
            + "|System\\.(?:out|err)\\.print\\w*)$"
    );
    private static final Pattern VIEW_PATH = Pattern.compile("(?:Screen|View|Widgets|Controls)\\.kt$");

    record Issue(String rule, int line, int column) {}
    record Result(String file, List<Issue> issues) {}

    private final List<Issue> issues = new ArrayList<>();
    private final Document document;
    private final boolean test;
    private final boolean theme;
    private final boolean view;
    private final String feature;
    private final int maxLines;
    private final int maxParameters;
    private final int maxDepth;

    InspectKotlin(KtFile file, String path, String[] args) {
        document = file.getViewProvider().getDocument();
        test = path.matches(".*/src/(?:androidTest|test|testFixtures)(?:[A-Z][\\w]*)?/.*");
        theme = path.contains("/theme/") || path.contains("/accessibility/");
        view = VIEW_PATH.matcher(path).find() || PsiTreeUtil.findChildrenOfType(file, KtAnnotationEntry.class).stream()
            .anyMatch(annotation -> annotation.getShortName() != null && annotation.getShortName().asString().equals("Composable"));
        feature = featureName(file.getPackageFqName().asString());
        maxLines = Integer.parseInt(args[0]);
        maxParameters = Integer.parseInt(args[1]);
        maxDepth = Integer.parseInt(args[2]);
    }

    static String featureName(String name) {
        var match = FEATURE.matcher(name);
        return match.find() ? match.group(1) : "";
    }

    void report(PsiElement node, String rule) {
        int offset = node.getTextOffset();
        int row = document.getLineNumber(offset);
        issues.add(new Issue(rule, row + 1, offset - document.getLineStartOffset(row) + 1));
    }

    void inspectImport(KtImportDirective node) {
        if (node.getImportedFqName() == null) return;
        var name = node.getImportedFqName().asString();
        var other = featureName(name);
        if (!feature.isEmpty() && !other.isEmpty() && !feature.equals(other)) report(node, "feature-import");
        if (view && VIEW_IO.matcher(name).find()) report(node, "view-io");
    }

    void inspectCall(KtCallExpression node) {
        if (node.getCalleeExpression() == null) return;
        var name = node.getCalleeExpression().getText();
        var qualified = node.getParent() instanceof KtQualifiedExpression expression && expression.getSelectorExpression() == node
            ? expression.getReceiverExpression().getText() + "." + name : name;
        if (name.equals("println") || name.equals("print") || name.equals("printStackTrace") || LOGGING.matcher(qualified).find()) {
            report(node, "unsafe-log");
        }
        if (test) return;
        if (view && IO.contains(name)) report(node, "view-io");
        if (!theme && Set.of("Color", "Font", "FontFamily", "TextUnit").contains(name)) report(node, "literal-theme");
        for (var arg : node.getValueArguments()) {
            if (!(arg.getArgumentExpression() instanceof KtStringTemplateExpression text) || text.getEntries().length == 0) continue;
            var label = arg.getArgumentName() == null ? "" : arg.getArgumentName().getAsName().asString();
            if (LABELS.contains(name) || (view && TEXT_ARGUMENTS.contains(label))) report(text, "unlocalized");
        }
    }

    void inspectMember(KtFunction member) {
        if (member instanceof KtPrimaryConstructor ctor && ctor.getContainingClassOrObject() instanceof KtClass klass
            && klass.isData()) return;
        int first = document.getLineNumber(member.getTextOffset());
        int last = document.getLineNumber(member.getTextRange().getEndOffset() - 1);
        if (last - first + 1 > maxLines) report(member, "max-lines-per-function");
        if (member.getValueParameters().size() > maxParameters) report(member, "max-params");
    }

    boolean branches(PsiElement node) {
        if (node instanceof KtIfExpression) {
            return !(node.getParent().getParent() instanceof KtIfExpression parent && parent.getElse() == node);
        }
        return node instanceof KtLoopExpression || node instanceof KtWhenExpression || node instanceof KtTryExpression;
    }

    void inspect(PsiElement node, int depth) {
        if (node instanceof PsiErrorElement) report(node, "parse-error");
        if (node instanceof KtNamedFunction || node instanceof KtConstructor<?>) {
            inspectMember((KtFunction)node);
            depth = 0;
        }
        if (branches(node) && ++depth > maxDepth) report(node, "max-depth");
        if (node instanceof KtCallExpression call) inspectCall(call);
        if (!test) {
            if (node instanceof KtImportDirective directive) inspectImport(directive);
            if (!theme && node instanceof KtDotQualifiedExpression field) {
                if (field.getReceiverExpression() instanceof KtConstantExpression &&
                    field.getSelectorExpression() != null && Set.of("dp", "sp").contains(field.getSelectorExpression().getText())) {
                    report(field, "literal-theme");
                }
                if (Set.of("Color", "FontFamily", "FontWeight").contains(field.getReceiverExpression().getText())) {
                    report(field, "literal-theme");
                }
            }
        }
        for (var child = node.getFirstChild(); child != null; child = child.getNextSibling()) inspect(child, depth);
    }

    public static void main(String[] args) throws Exception {
        var disposable = Disposer.newDisposable();
        try {
            var configuration = new CompilerConfiguration();
            FrontendConfigurationKeysKt.setExtensionsStorage(configuration, new CompilerPluginRegistrar.ExtensionStorage());
            var environment = KotlinCoreEnvironment.createForProduction(
                disposable, configuration, EnvironmentConfigFiles.JVM_CONFIG_FILES
            );
            var factory = new KtPsiFactory(environment.getProject(), false);
            var encoder = new Gson();
            for (int i = 3; i < args.length; i++) {
                var path = Path.of(args[i]);
                var file = factory.createFile(path.getFileName().toString(), Files.readString(path).replace("\r\n", "\n"));
                var scan = new InspectKotlin(file, args[i], args);
                scan.inspect(file, 0);
                System.out.println(encoder.toJson(new Result(args[i], scan.issues)));
            }
        } finally {
            Disposer.dispose(disposable);
        }
    }
}
