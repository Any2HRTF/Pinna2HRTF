import Charts
import SwiftUI

struct HRTFViewerView: View {
    @StateObject private var model: HRTFViewerModel
    @State private var showsOptions = false
    @State private var hover: (column: Int, row: Int)?

    init(selection: HRTFSelection) { _model = StateObject(wrappedValue: HRTFViewerModel(selection: selection)) }

    var body: some View {
        VStack(spacing: 0) {
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 8) { planeSelectors; frequencySelectors; Spacer(minLength: 0); actions }
                VStack(alignment: .leading, spacing: 8) { HStack(spacing: 8) { planeSelectors }; HStack(spacing: 8) { frequencySelectors; actions } }
                VStack(alignment: .leading, spacing: 8) { HStack(spacing: 8) { planeSelectors }; HStack(spacing: 8) { frequencySelectors }; HStack(spacing: 8) { actions } }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(12)
            Divider()
            ZStack {
                if let plot = model.plot {
                    VStack(spacing: 0) {
                        HRTFHeatmap(plot: plot, model: model, logarithmic: logarithmic, hover: $hover)
                            .padding(.init(top: 16, leading: 12, bottom: 12, trailing: 12))
                        if let row = model.selectedRow, row < plot.y.count {
                            Divider()
                            spectrum(plot, row: row).frame(height: 180).padding(12)
                        }
                    }
                    .opacity(model.loading ? 0.5 : 1)
                }
                if let error = model.error {
                    VStack(spacing: 12) {
                        Image(systemName: "exclamationmark.triangle").font(.title)
                        Text(error).textSelection(.enabled).multilineTextAlignment(.center)
                    }
                    .padding(20)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .background(.regularMaterial)
                } else if model.plot == nil {
                    ProgressView("Loading HRTF…")
                }
            }
            .frame(maxHeight: .infinity)
            .overlay(alignment: .topTrailing) { readout.padding(18) }
        }
        .task { await model.open() }
        .task(id: model.requestKey) { await model.load() }
        .onChange(of: model.lockScale) { if !model.lockScale { Task { await model.load() } } }
        .alert("Export PNG", isPresented: Binding(get: { model.exportMessage != nil }, set: { if !$0 { model.exportMessage = nil } })) {
            Button("OK") { model.exportMessage = nil }
        } message: { Text(model.exportMessage ?? "") }
    }

    @ViewBuilder private var planeSelectors: some View {
        Picker("Plane", selection: $model.plane) {
            ForEach(HRTFPlane.allCases) { Text($0.title).tag($0) }
        }
        .frame(width: 170)
        if let title = model.plane.offsetTitle {
            LabeledContent(title) {
                TextField(title, value: $model.offset, format: .number).labelsHidden().frame(width: 52)
                Text("°")
            }
        }
        Picker("Display", selection: $model.display) {
            ForEach(HRTFDisplay.allCases) { Text($0.title).tag($0) }
        }
        .frame(width: 220)
    }

    @ViewBuilder private var frequencySelectors: some View {
        if model.display == .magnitude {
            Picker("Frequency", selection: $model.frequencyRange) {
                ForEach(HRTFFrequencyRange.allCases) { Text($0.title).tag($0) }
            }
            .frame(width: 190)
            if model.frequencyRange == .custom {
                TextField("Minimum", value: $model.minimumFrequency, format: .number.grouping(.never)).frame(width: 64)
                Text("–")
                TextField("Maximum", value: $model.maximumFrequency, format: .number.grouping(.never)).frame(width: 64)
                Text("Hz")
            }
        }
    }

    @ViewBuilder private var actions: some View {
        Button("Options", systemImage: "slider.horizontal.3") { showsOptions.toggle() }
            .popover(isPresented: $showsOptions, arrowEdge: .bottom) { options }
        Button("Export PNG…") { model.export() }
            .disabled(model.plot == nil)
    }

    private var options: some View {
        Form {
            if model.sources.count > 1 {
                Picker("SOFA file", selection: Binding(get: { model.source.path }, set: { model.source = URL(fileURLWithPath: $0) })) {
                    ForEach(model.sources, id: \.path) { Text($0.label).tag($0.path) }
                }
            }
            LabeledContent("Plane tolerance") {
                TextField("Plane tolerance", value: $model.tolerance, format: .number).labelsHidden().frame(width: 52)
                Text("°")
            }
            Toggle("Logarithmic frequency axis", isOn: $model.logFrequency).disabled(model.display != .magnitude)
            Picker("Smoothing", selection: $model.smoothing) {
                Text("Off").tag(0)
                Text("1/12 octave").tag(12)
                Text("1/6 octave").tag(6)
                Text("1/3 octave").tag(3)
            }
            .disabled(model.display != .magnitude)
            Picker("Dynamic range", selection: $model.dynamicRange) {
                ForEach([30.0, 40, 50, 60, 80], id: \.self) { Text("\(Int($0)) dB").tag($0) }
            }
            Toggle("Normalize to maximum", isOn: $model.normalize)
            Toggle("Lock color scale", isOn: $model.lockScale)
                .help("Keep the color range when changing the plane, display or file")
        }
        .formStyle(.grouped)
        .frame(width: 340)
    }

    @ViewBuilder private var readout: some View {
        if let plot = model.plot, let hover, hover.row < plot.y.count, hover.column < plot.x.count {
            Text("\(HRTFHeatmap.label(plot.x[hover.column], frequency: plot.xLabel.hasPrefix("Frequency"))) · \(Int(plot.y[hover.row].rounded()))° · \(plot.values[hover.row][hover.column], format: .number.precision(.fractionLength(1))) dB")
                .font(.caption.monospacedDigit())
                .padding(.horizontal, 8).padding(.vertical, 5)
                .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 6))
        }
    }

    private var logarithmic: Bool { model.logFrequency && model.display == .magnitude }

    private func spectrum(_ plot: HRTFPlot, row: Int) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text("\(model.ear.capitalized) ear, \(Int(plot.y[row].rounded()))° \(plot.yLabel.components(separatedBy: " (").first?.lowercased() ?? "")")
                    .font(.callout.weight(.semibold))
                Spacer()
                Button("Close", systemImage: "xmark") { model.selectedRow = nil }
                    .labelStyle(.iconOnly).buttonStyle(.borderless)
            }
            Chart(Array(zip(plot.x, plot.values[row])), id: \.0) { point in
                LineMark(x: .value(plot.xLabel, point.0), y: .value(plot.unit, point.1))
            }
            .chartXScale(domain: (plot.x.first ?? 0)...(plot.x.last ?? 1), type: logarithmic ? .log : .linear)
            .chartXAxis {
                AxisMarks(values: HRTFHeatmap.axisTicks(plot.x, logarithmic: logarithmic, count: 6)) { value in
                    AxisGridLine()
                    AxisTick()
                    AxisValueLabel { Text(HRTFHeatmap.tickLabel(value.as(Double.self) ?? 0, frequency: plot.xLabel.hasPrefix("Frequency"))) }
                }
            }
            .chartXAxisLabel(plot.xLabel)
            .chartYAxisLabel(plot.unit)
        }
    }
}

struct HRTFHeatmap: View {
    let plot: HRTFPlot
    @ObservedObject var model: HRTFViewerModel
    let logarithmic: Bool
    @Binding var hover: (column: Int, row: Int)?
    private let inset = EdgeInsets(top: 4, leading: 62, bottom: 42, trailing: 92)

    static func label(_ value: Double, frequency: Bool) -> String {
        if frequency { return value >= 1000 ? "\((value / 1000).formatted(.number.precision(.fractionLength(0...2)))) kHz" : "\(Int(value.rounded())) Hz" }
        return "\(value.formatted(.number.precision(.fractionLength(0...2)))) ms"
    }

    static func tickLabel(_ value: Double, frequency: Bool) -> String {
        guard frequency else { return (value + 0).formatted(.number.precision(.fractionLength(0...2))) }
        return value >= 1000 ? "\((value / 1000).formatted(.number.precision(.fractionLength(0...1))))k" : "\(Int(value.rounded()))"
    }

    static func axisTicks(_ values: [Double], logarithmic: Bool, count: Int) -> [Double] {
        guard let low = values.first, let high = values.last else { return [] }
        guard logarithmic else { return ticks(low, high, count: count) }
        return (Int(floor(log10(max(low, 1))))...Int(ceil(log10(max(high, 1))))).flatMap { decade in [1.0, 2, 5].map { $0 * pow(10, Double(decade)) } }.filter { $0 >= low && $0 <= high }
    }

    private func edges(_ values: [Double]) -> [Double] {
        guard values.count > 1 else { return [(values.first ?? 0) - 1, (values.first ?? 0) + 1] }
        let middles = zip(values, values.dropFirst()).map { ($0 + $1) / 2 }
        return [values[0] - (middles[0] - values[0])] + middles + [values[values.count - 1] + (values[values.count - 1] - middles[middles.count - 1])]
    }

    private var columns: [Double] { edges(plot.x.map { logarithmic ? log10($0) : $0 }) }
    private var rows: [Double] { edges(plot.y) }

    private static func ticks(_ low: Double, _ high: Double, count: Int) -> [Double] {
        let raw = (high - low) / Double(max(count, 1))
        let magnitude = pow(10, floor(log10(raw)))
        let step = [1.0, 2, 5, 10].map { $0 * magnitude }.first { $0 >= raw } ?? raw
        return stride(from: ceil(low / step) * step, through: high + step * 1e-9, by: step).map { $0 }
    }

    private func xTicks(_ low: Double, _ high: Double, width: Double) -> [Double] {
        guard logarithmic else { return Self.ticks(low, high, count: max(Int(width / 90), 2)) }
        return (Int(floor(low))...Int(ceil(high))).flatMap { decade in [1.0, 2, 5].map { log10($0) + Double(decade) } }.filter { $0 >= low && $0 <= high }
    }

    var body: some View {
        GeometryReader { geometry in
            let area = CGRect(x: inset.leading, y: inset.top, width: max(geometry.size.width - inset.leading - inset.trailing, 10), height: max(geometry.size.height - inset.top - inset.bottom, 10))
            let columns = columns, rows = rows
            let x0 = columns.first ?? 0, x1 = columns.last ?? 1, y0 = rows.first ?? 0, y1 = rows.last ?? 1
            let px = { (value: Double) in area.minX + (value - x0) / (x1 - x0) * area.width }
            let py = { (value: Double) in area.maxY - (value - y0) / (y1 - y0) * area.height }
            ZStack(alignment: .topLeading) {
                Canvas { context, _ in
                    for (row, values) in plot.values.enumerated() {
                        let top = py(rows[row + 1]), bottom = py(rows[row])
                        for (column, value) in values.enumerated() {
                            let left = px(columns[column]), right = px(columns[column + 1])
                            context.fill(Path(CGRect(x: left, y: top, width: right - left + 0.5, height: bottom - top + 0.5)), with: .color(model.color(value)))
                        }
                    }
                    if let row = model.selectedRow, row < plot.y.count {
                        context.stroke(Path(CGRect(x: area.minX, y: py(rows[row + 1]), width: area.width, height: py(rows[row]) - py(rows[row + 1]))), with: .color(.white), lineWidth: 1.5)
                    }
                    let frame = Path { path in
                        path.move(to: CGPoint(x: area.minX, y: area.minY)); path.addLine(to: CGPoint(x: area.minX, y: area.maxY)); path.addLine(to: CGPoint(x: area.maxX, y: area.maxY))
                    }
                    context.stroke(frame, with: .color(.secondary), lineWidth: 1)
                    let frequency = plot.xLabel.hasPrefix("Frequency")
                    for tick in xTicks(x0, x1, width: area.width) {
                        let x = px(tick)
                        context.stroke(Path { $0.move(to: CGPoint(x: x, y: area.maxY)); $0.addLine(to: CGPoint(x: x, y: area.maxY + 4)) }, with: .color(.secondary))
                        let text = Self.tickLabel(logarithmic ? pow(10, tick) : tick, frequency: frequency)
                        context.draw(Text(text).font(.caption).foregroundStyle(.secondary), at: CGPoint(x: x, y: area.maxY + 6), anchor: .top)
                    }
                    for tick in Self.ticks(y0, y1, count: max(Int(area.height / 45), 2)) {
                        let y = py(tick)
                        context.stroke(Path { $0.move(to: CGPoint(x: area.minX - 4, y: y)); $0.addLine(to: CGPoint(x: area.minX, y: y)) }, with: .color(.secondary))
                        context.draw(Text("\(Int(tick.rounded()))").font(.caption).foregroundStyle(.secondary), at: CGPoint(x: area.minX - 6, y: y), anchor: .trailing)
                    }
                    context.draw(Text(frequency ? "Frequency (\(logarithmic ? "Hz, log" : "Hz"))" : plot.xLabel).font(.callout), at: CGPoint(x: area.midX, y: area.maxY + 24), anchor: .top)
                    var rotated = context
                    rotated.translateBy(x: 14, y: area.midY)
                    rotated.rotate(by: .degrees(-90))
                    rotated.draw(Text(plot.yLabel).font(.callout), at: .zero, anchor: .center)
                    let bar = CGRect(x: area.maxX + 18, y: area.minY, width: 14, height: area.height)
                    context.fill(Path(bar), with: .linearGradient(Gradient(colors: model.colors.reversed()), startPoint: CGPoint(x: bar.midX, y: bar.minY), endPoint: CGPoint(x: bar.midX, y: bar.maxY)))
                    context.stroke(Path(bar), with: .color(.secondary), lineWidth: 0.5)
                    let scale = model.scale
                    for tick in Self.ticks(scale.lowerBound, scale.upperBound, count: max(Int(area.height / 45), 2)) {
                        let y = bar.maxY - (tick - scale.lowerBound) / (scale.upperBound - scale.lowerBound) * bar.height
                        context.draw(Text("\(Int(tick.rounded()))").font(.caption).foregroundStyle(.secondary), at: CGPoint(x: bar.maxX + 5, y: y), anchor: .leading)
                    }
                    var unit = context
                    unit.translateBy(x: bar.maxX + 44, y: area.midY)
                    unit.rotate(by: .degrees(-90))
                    unit.draw(Text(plot.unit).font(.caption), at: .zero, anchor: .center)
                }
                .drawingGroup()
                Color.clear
                    .frame(width: area.width, height: area.height)
                    .offset(x: area.minX, y: area.minY)
                    .contentShape(Rectangle())
                    .onContinuousHover { phase in
                        if case .active(let point) = phase { hover = cell(at: CGPoint(x: point.x + area.minX, y: point.y + area.minY), px: px, py: py) } else { hover = nil }
                    }
                    .gesture(SpatialTapGesture().onEnded { tap in
                        model.selectedRow = cell(at: CGPoint(x: tap.location.x + area.minX, y: tap.location.y + area.minY), px: px, py: py)?.row
                    })
            }
        }
        .accessibilityElement()
        .accessibilityLabel("\(model.ear.capitalized) ear HRTF, \(plot.yLabel) over \(plot.xLabel)")
    }

    private func cell(at point: CGPoint, px: (Double) -> Double, py: (Double) -> Double) -> (column: Int, row: Int)? {
        let columns = columns, rows = rows
        guard let column = (0..<plot.x.count).first(where: { point.x >= px(columns[$0]) && point.x <= px(columns[$0 + 1]) }),
              let row = (0..<plot.y.count).first(where: { point.y <= py(rows[$0]) && point.y >= py(rows[$0 + 1]) }) else { return nil }
        return (column, row)
    }
}
