import type { Metadata } from "next";
import { OperatorScreen } from "@/components/operator";

export const metadata: Metadata = { title: "Operator" };

export default function OperatorPage() {
  return <OperatorScreen />;
}
